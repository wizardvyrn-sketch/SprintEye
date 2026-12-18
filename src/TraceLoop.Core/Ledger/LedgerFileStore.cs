using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>台帳への書き込みの失敗の種類。<see cref="Code"/> は画面との契約のエラーコード（spec 05 §5.7）。</summary>
public abstract class LedgerException(string code, string message, bool retryable) : Exception(message)
{
    public string Code { get; } = code;
    public bool Retryable { get; } = retryable;
}

/// <summary>他のプロセスがロックを持っている（再試行できる）。</summary>
public sealed class LedgerBusyException(string holder) : LedgerException("E_LEDGER_BUSY", $"台帳は使用中です: {holder}", true)
{
    public string Holder { get; } = holder;
}

/// <summary>読んだ後に他で変わっていた（手編集・git pull・他のプロセスの更新）。何も書かずに中止した。読み直してやり直す。</summary>
public sealed class LedgerConflictException(string rel) : LedgerException("E_CONFLICT", $"他で変更されています（読み直してください）: {rel}", false)
{
    public string Rel { get; } = rel;
}

/// <summary>台帳の schema がこのツールより新しい。読み取り専用。</summary>
public sealed class LedgerReadOnlyException(string message) : LedgerException("E_LEDGER_READONLY", message, false);

/// <summary>書くと台帳の検査に違反する、または台帳が壊れていて書けない。何も書かなかった。</summary>
public sealed class LedgerInvalidException(string message, IReadOnlyList<Diag> diags) : LedgerException("E_LEDGER_INVALID", message, false)
{
    public IReadOnlyList<Diag> Diags { get; } = diags;
}

/// <summary>操作の入力が正しくない（存在しない ID の指定など）。</summary>
public sealed class LedgerRequestException(string message) : LedgerException("E_BAD_REQUEST", message, false);

/// <summary>1 つのファイルの変更。NewContent が null なら削除。ExpectedOldHash が null なら「存在しないはず」（新規作成）。</summary>
public sealed record FileChange(string Rel, byte[]? NewContent, string? ExpectedOldHash);

public sealed record ApplyResult(int Written, int Deleted, bool NoOp, int Recovered);

/// <summary>
/// 台帳フォルダへの原子的な書き込み（spec 03 §3.6.13、R-04。試作 ledger-write-spike の製品化）。
/// 1 操作 = 1 トランザクション: ①ロック ②復旧の確認 ③照合（読んだ時点と同じか）④意図の記録（ジャーナルに新しい内容を fsync、最後に manifest を置き換えで確定）
/// ⑤反映（同一ボリューム内の置き換え）⑥後始末。途中で落ちても「全部反映」か「全く反映しない」になる。
/// </summary>
public sealed class LedgerFileStore(string root)
{
    public int LockTimeoutMs { get; set; } = 5000;
    /// <summary>大きな操作の前の控えの名前（backup/&lt;日時&gt;-&lt;名前&gt;/ に対象ファイルを写す。最新 10 件を残す）。通常の操作は null。</summary>
    public string? BackupName { get; set; }
    public Func<DateTimeOffset> Now { get; set; } = () => AmbientClock.Default.GetLocalNow();
    /// <summary>ログ（ロックの待ち・復旧・控え・競合を書く。spec 08 §8.1.4）。</summary>
    public TraceLog Log { get; set; } = TraceLog.Off;

    /// <summary>
    /// 故障の注入（テスト・シナリオ用）。各手順の境目で呼ばれる。例外を投げると、その場でプロセスが落ちたのと同じ状態になる。
    /// 停止点の名前（固定。spec 08 U-08-5）: locked・recovered・verified・backed-up・journal-&lt;i&gt;・manifest・committed・applied-&lt;i&gt;・journal-removed。
    /// </summary>
    public Action<string>? StepHook { get; set; }
    /// <summary>直近の Apply で、確定点（manifest の置き換え）を過ぎたか。</summary>
    public bool Committed { get; private set; }

    const int KeepBackups = 10;

    string P(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
    void Step(string label) => StepHook?.Invoke(label);

    public static string HashOf(byte[]? bytes) => bytes is null ? "absent" : Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // ---- ロック: OS のファイルロック（共有なしで開く）。プロセスが落ちれば OS が解放するので、古いロックが残らない ----
    FileStream AcquireLock()
    {
        Directory.CreateDirectory(root);
        var sw = Stopwatch.StartNew();
        var path = Path.Combine(root, ".lock");
        while (true)
        {
            try
            {
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if (sw.ElapsedMilliseconds > 0) Log.Write(new LedgerLockEvent(sw.ElapsedMilliseconds, LogLockOutcome.Acquired) { Op = _opId });
                // 保持者の情報は別ファイル（Windows は共有なしのロックファイルを他が読めない）。表示専用で、生死の判断には使わない
                var info = JsonSerializer.SerializeToUtf8Bytes(new { user = Environment.UserName, machine = Environment.MachineName, pid = Environment.ProcessId, at = Now().ToString("s") });
                File.WriteAllBytes(Path.Combine(root, ".lock.info"), info);
                return fs;
            }
            catch (IOException)
            {
                if (sw.ElapsedMilliseconds > LockTimeoutMs)
                {
                    Log.Write(new LedgerLockEvent(sw.ElapsedMilliseconds, LogLockOutcome.Busy) { Op = _opId });
                    throw new LedgerBusyException(Holder());
                }
                Thread.Sleep(10);
            }
        }
    }

    string Holder()
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, ".lock.info")));
            var e = doc.RootElement;
            return $"利用者 {e.GetProperty("user").GetString()}・PC {e.GetProperty("machine").GetString()}・PID {e.GetProperty("pid").GetInt32()}・開始 {e.GetProperty("at").GetString()}";
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException)
        {
            return "（保持者は不明）";
        }
    }

    static void WriteDurable(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        fs.Write(data);
        fs.Flush(true);   // fsync
    }

    /// <summary>ロックが他に持たれているかを調べる（診断用。書き込みはしない）。</summary>
    public (bool Busy, string? Holder) ProbeLock()
    {
        var lockFile = Path.Combine(root, ".lock");
        if (!File.Exists(lockFile)) return (false, null);   // 調べるだけで、台帳のフォルダには何も作らない
        try
        {
            using var fs = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return (false, null);
        }
        catch (IOException) { return (true, Holder()); }
        catch (UnauthorizedAccessException) { return (false, null); }
    }

    byte[]? Read(string rel) => File.Exists(P(rel)) ? SharedIo.ReadAllBytes(P(rel)) : null;

    string? _opId;

    /// <param name="opId">操作の ID（16 進 8 桁）。ジャーナルの名前・履歴の ref・ログの op に共通で使う。省略すると新しく作る。</param>
    public ApplyResult Apply(IReadOnlyList<FileChange> changes, string? opId = null)
    {
        Committed = false;
        _opId = opId ?? Guid.NewGuid().ToString("N")[..8];
        using var lk = AcquireLock();
        Step("locked");
        var recovered = RecoverLocked();
        Step("recovered");

        // 照合: 読んだ時点の内容と今が同じか。違えば何も書かずに中止（読み直して再適用）
        foreach (var c in changes)
            if (HashOf(Read(c.Rel)) != (c.ExpectedOldHash ?? "absent"))
            {
                var stem = Path.GetFileNameWithoutExtension(c.Rel);
                Log.Write(new LedgerConflictEvent(LogId.TryFrom(stem, out var cid) ? [cid] : [], 1) { Op = _opId });
                throw new LedgerConflictException(c.Rel);
            }
        Step("verified");

        // 内容が変わらないものは書かない（更新時刻・差分を動かさない）
        var effective = changes.Where(c => c.NewContent is null ? File.Exists(P(c.Rel)) : HashOf(c.NewContent) != HashOf(Read(c.Rel))).ToList();
        if (effective.Count == 0) return new ApplyResult(0, 0, true, recovered);

        if (BackupName is not null) Backup(effective);
        Step("backed-up");

        var jd = P($"journal/{_opId}");
        Directory.CreateDirectory(jd);
        for (int i = 0; i < effective.Count; i++)
            if (effective[i].NewContent is { } nc) { WriteDurable(Path.Combine(jd, $"{i}.new"), nc); Step($"journal-{i}"); }
        var manifest = effective.Select((c, i) => new { rel = c.Rel, @new = c.NewContent is null ? null : $"{i}.new", newHash = HashOf(c.NewContent) }).ToList();
        WriteDurable(Path.Combine(jd, "manifest.tmp"), JsonSerializer.SerializeToUtf8Bytes(manifest));
        Step("manifest");
        File.Move(Path.Combine(jd, "manifest.tmp"), Path.Combine(jd, "manifest.json"));   // 確定点
        Committed = true;
        Step("committed");

        for (int i = 0; i < effective.Count; i++)
        {
            ApplyOne(effective[i], effective[i].NewContent is null ? "" : Path.Combine(jd, $"{i}.new"));
            Step($"applied-{i}");
        }
        Directory.Delete(jd, true);
        Step("journal-removed");
        return new ApplyResult(effective.Count(c => c.NewContent is not null), effective.Count(c => c.NewContent is null), false, recovered);
    }

    void ApplyOne(FileChange c, string newFile)
    {
        var target = P(c.Rel);
        if (c.NewContent is null) { if (File.Exists(target)) SharedIo.Retry(() => File.Delete(target)); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        SharedIo.Retry(() => File.Move(newFile, target, overwrite: true));   // 同一ボリューム内の置き換え（NTFS では MoveFileEx の置き換え = 原子的）
    }

    void Backup(IReadOnlyList<FileChange> changes)
    {
        var dir = P($"backup/{Now():yyyyMMdd-HHmmss}-{BackupName}");
        foreach (var c in changes)
            if (File.Exists(P(c.Rel)))
            {
                var dst = Path.Combine(dir, c.Rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(P(c.Rel), dst, overwrite: true);
            }
        var backups = Directory.Exists(P("backup")) ? Directory.GetDirectories(P("backup")).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal).ToList() : [];
        foreach (var old in backups.Take(Math.Max(0, backups.Count - KeepBackups))) Directory.Delete(old, true);
        Log.Write(new LedgerBackupEvent(changes.Count(c => File.Exists(P(c.Rel))), Math.Min(backups.Count, KeepBackups)) { Op = _opId });
    }

    /// <summary>前回の操作が途中で終わっていれば終わらせる（確定済みはロールフォワード、未確定は捨てる）。復旧した操作の数を返す。</summary>
    public int Recover()
    {
        using var lk = AcquireLock();
        return RecoverLocked();
    }

    int RecoverLocked()
    {
        int n = 0;
        var jroot = P("journal");
        if (Directory.Exists(jroot))
            foreach (var jd in Directory.GetDirectories(jroot))
            {
                var mf = Path.Combine(jd, "manifest.json");
                var jname = Path.GetFileName(jd);
                var committed = File.Exists(mf);   // 消す前に判定する（消したあとでは常に「未確定」に見えてしまう）
                var files = Directory.EnumerateFiles(jd).Count(f => f.EndsWith(".new"));
                if (committed)
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(mf));
                    files = doc.RootElement.GetArrayLength();
                    foreach (var e in doc.RootElement.EnumerateArray())
                    {
                        var target = P(e.GetProperty("rel").GetString()!);
                        var nf = e.GetProperty("new").GetString();
                        if (nf is null) { if (File.Exists(target)) SharedIo.Retry(() => File.Delete(target)); continue; }
                        var src = Path.Combine(jd, nf);
                        if (File.Exists(src)) { Directory.CreateDirectory(Path.GetDirectoryName(target)!); SharedIo.Retry(() => File.Move(src, target, overwrite: true)); }
                        // src が無ければ反映済み（置き換えで消えた）
                    }
                }
                Directory.Delete(jd, true);   // 未確定は、何も反映していないので捨てる
                if (System.Text.RegularExpressions.Regex.IsMatch(jname, "^[0-9a-f]{8}$"))
                    Log.Write(new LedgerRecoverEvent(committed ? LogRecoverAction.RollForward : LogRecoverAction.Discard, jname, files) { Op = _opId });
                n++;
            }
        foreach (var t in Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "cache" + Path.DirectorySeparatorChar))) File.Delete(t);
        return n;
    }
}
