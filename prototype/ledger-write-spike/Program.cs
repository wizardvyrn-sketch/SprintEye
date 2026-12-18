// 検証プロト（使い捨て）: R-04「台帳の書き込みの規則」の確認。
//   - 1 操作が複数ファイルにまたがっても、途中で落ちたとき「全部反映」か「全く反映しない」になること（意図の記録 = ジャーナル + ロールフォワード）
//   - 操作ごとの短いロック（OS のファイルロック）+ 読んだ時点の内容との照合（CAS）で、複数プロセスの更新が失われないこと
//   - 手編集・git pull による変更を、起動時の stat 走査で検知できること（SQLite の古さの検知の部品）
//   - それぞれのコスト（fsync、1 万ファイルの走査）
// 使い方: dotnet run -c Release -- <作業フォルダ（空にして使う）>

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args.Length >= 1 && args[0] == "--worker") return Worker.Run(args[1], int.Parse(args[2]), args[3]);
if (args.Length < 1) { Console.Error.WriteLine("usage: <work dir>"); return 2; }
Console.OutputEncoding = Encoding.UTF8;
var work = Path.GetFullPath(args[0]);
if (Directory.Exists(work)) Directory.Delete(work, true);
Directory.CreateDirectory(work);
int failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "OK  " : "NG  ")}{what}"); if (!ok) failures++; }

// ---------------------------------------------------------------- 1. クラッシュ注入（全ての停止点）
Console.WriteLine("1. 複数ファイルの操作を、あらゆる停止点で落として復旧する");
// 操作: seq.yml を更新、新しい ID のファイルを作る、既存 2 ファイルを書き換える、1 ファイルを削除する（統合・附番を模した 5 ファイル）
Dictionary<string, string> Seed() => new()
{
    ["seq.yml"] = "counters: 1\n", ["features/F1.yml"] = "id: F1\nstatus: active\n", ["features/F2.yml"] = "id: F2\nstatus: active\n",
    ["features/F3.yml"] = "id: F3\n", ["changes/C1.yml"] = "id: C1\nrefs: F2\n",
};
Dictionary<string, string?> Target() => new()
{
    ["seq.yml"] = "counters: 2\n", ["features/F4.yml"] = "id: F4\n", ["features/F2.yml"] = "id: F2\nstatus: merged\nmerged_into: F4\n",
    ["changes/C1.yml"] = "id: C1\nrefs: F4\n", ["features/F3.yml"] = null,
};
int points = 0; var bad = new List<string>();
for (int crash = 0; ; crash++)
{
    var dir = Path.Combine(work, $"crash{crash}"); Directory.CreateDirectory(dir);
    foreach (var (p, c) in Seed()) { var f = Path.Combine(dir, p); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, c, new UTF8Encoding(false)); }
    var store = new Store(dir) { CrashAt = crash };
    var expected = Seed().ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
    var changes = Target().Select(kv => new Change(kv.Key, kv.Value is null ? null : Encoding.UTF8.GetBytes(kv.Value), Store.HashOf(expected.GetValueOrDefault(kv.Key) is { } o ? Encoding.UTF8.GetBytes(o) : null))).ToList();
    bool crashed = false;
    try { store.Apply(changes); } catch (SimulatedCrash) { crashed = true; }
    if (!crashed) { points = crash; Check(true, $"停止点 {points} 個すべてで検査し、最後の 1 回は落ちずに完了"); break; }
    // 再起動を模す: 新しい Store で回復
    var recovered = new Store(dir); recovered.Recover();
    var state = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "journal")).ToDictionary(f => Path.GetRelativePath(dir, f).Replace('\\', '/'), f => (string?)File.ReadAllText(f));
    state.Remove(".lock"); state.Remove(".lock.info");
    var old = Seed().ToDictionary(kv => kv.Key, kv => (string?)kv.Value);
    var neu = new Dictionary<string, string?>(old); foreach (var (p, c) in Target()) { if (c is null) neu.Remove(p); else neu[p] = c; }
    bool isOld = state.Count == old.Count && state.All(kv => old.TryGetValue(kv.Key, out var v) && v == kv.Value);
    bool isNew = state.Count == neu.Count && state.All(kv => neu.TryGetValue(kv.Key, out var v) && v == kv.Value);
    var committed = store.CommittedBeforeCrash;
    if (!(isOld || isNew)) bad.Add($"停止点 {crash} ({store.CrashLabel}): 中途半端");
    else if (committed && !isNew) bad.Add($"停止点 {crash} ({store.CrashLabel}): 確定後なのに反映されていない");
    else if (!committed && !isOld) bad.Add($"停止点 {crash} ({store.CrashLabel}): 確定前なのに反映された");
    if (Directory.Exists(Path.Combine(dir, "journal")) && Directory.EnumerateFileSystemEntries(Path.Combine(dir, "journal")).Any()) bad.Add($"停止点 {crash}: ジャーナルが残った");
    if (Directory.EnumerateFiles(dir, "*.tmp", SearchOption.AllDirectories).Any()) bad.Add($"停止点 {crash}: 一時ファイルが残った");
    points = crash + 1;
}
Check(bad.Count == 0, $"全停止点で『全部反映』か『全く反映しない』になり、確定の前後で期待どおり、残骸なし（問題 {bad.Count} 件）");
foreach (var b in bad.Take(10)) Console.WriteLine("     " + b);

// ---------------------------------------------------------------- 2. 照合（CAS）: 読んだ後に他で変わったら書かない
Console.WriteLine("2. 読んだ後に他で変わったファイルは上書きしない（手編集・git pull との衝突）");
{
    var dir = Path.Combine(work, "cas"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "a.yml"), "v1\n");
    var store = new Store(dir); var read = File.ReadAllBytes(Path.Combine(dir, "a.yml"));
    File.WriteAllText(Path.Combine(dir, "a.yml"), "手で編集\n");          // 読んだ後に他が変えた
    bool conflict = false;
    try { store.Apply(new() { new Change("a.yml", Encoding.UTF8.GetBytes("v2\n"), Store.HashOf(read)) }); } catch (ConflictException) { conflict = true; }
    Check(conflict && File.ReadAllText(Path.Combine(dir, "a.yml")) == "手で編集\n", "変更を検知して中止し、他の人の編集を壊さない");
    bool created = false;   // 新規作成は『存在しないこと』を照合
    File.WriteAllText(Path.Combine(dir, "b.yml"), "他が先に作った\n");
    try { store.Apply(new() { new Change("b.yml", Encoding.UTF8.GetBytes("新規\n"), null) }); } catch (ConflictException) { created = true; }
    Check(created, "新規作成は、既に同名のファイルがあれば中止する（ID の衝突を検知）");
}

// ---------------------------------------------------------------- 3. 複数プロセスの更新が失われない
Console.WriteLine("3. 4 プロセスが同じファイルを 50 回ずつ読み・書き（ロック + 照合 + 再試行）");
{
    var dir = Path.Combine(work, "contend"); Directory.CreateDirectory(dir); File.WriteAllText(Path.Combine(dir, "counter.yml"), "0\n");
    var exe = Environment.ProcessPath!; var dll = typeof(Store).Assembly.Location;
    var sw = Stopwatch.StartNew(); var ps = new List<Process>();
    for (int i = 0; i < 4; i++)
        ps.Add(Process.Start(new ProcessStartInfo(exe, exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? $"\"{dll}\" --worker \"{dir}\" 50 w{i}" : $"--worker \"{dir}\" 50 w{i}") { UseShellExecute = false, RedirectStandardOutput = true })!);
    var outs = ps.Select(p => { var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return o.Trim(); }).ToList();
    var final = int.Parse(File.ReadAllText(Path.Combine(dir, "counter.yml")).Trim());
    Check(final == 200, $"最終値 {final}（期待 200）。{sw.ElapsedMilliseconds} ms。各プロセスの照合失敗の再試行: {string.Join(", ", outs)}");
    Check(!Directory.Exists(Path.Combine(dir, "journal")) || !Directory.EnumerateFileSystemEntries(Path.Combine(dir, "journal")).Any(), "ジャーナルが残っていない");
}

// ---------------------------------------------------------------- 4. ロックの保持者が落ちたら解放される
Console.WriteLine("4. ロックを持ったプロセスが落ちても、次の操作が進められる（PID ファイル方式の古いロックにならない）");
{
    var dir = Path.Combine(work, "stale"); Directory.CreateDirectory(dir);
    var exe = Environment.ProcessPath!; var dll = typeof(Store).Assembly.Location;
    var p = Process.Start(new ProcessStartInfo(exe, exe.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase) ? $"\"{dll}\" --worker \"{dir}\" -1 hold" : $"--worker \"{dir}\" -1 hold") { UseShellExecute = false, RedirectStandardOutput = true })!;
    p.StandardOutput.ReadLine();   // ロックを取ったという合図
    var s1 = new Store(dir) { LockTimeoutMs = 300 }; bool busy = false; string holder = "";
    try { s1.Apply(new() { new Change("x.yml", Encoding.UTF8.GetBytes("x\n"), null) }); } catch (LockBusyException e) { busy = true; holder = e.Holder; }
    Check(busy, $"保持者が生きている間は『使用中』で待つ（保持者の表示: {holder}）");
    p.Kill(); p.WaitForExit();
    var s2 = new Store(dir) { LockTimeoutMs = 2000 };
    s2.Apply(new() { new Change("x.yml", Encoding.UTF8.GetBytes("x\n"), null) });
    Check(File.Exists(Path.Combine(dir, "x.yml")), "強制終了のあとは、すぐ次の操作が通る");
}

// ---------------------------------------------------------------- 5. 手編集・git pull の検知（stat 走査）とコスト
Console.WriteLine("5. 外からの変更の検知（SQLite の古さの検知の部品）とコスト");
{
    var dir = Path.Combine(work, "scan"); Directory.CreateDirectory(Path.Combine(dir, "features")); Directory.CreateDirectory(Path.Combine(dir, "changes"));
    int N = 10000;
    for (int i = 0; i < N; i++) File.WriteAllText(Path.Combine(dir, i % 2 == 0 ? "features" : "changes", $"X{i:D5}.yml"), $"id: \"X{i:D5}\"\nstatus: \"有効\"\n");
    var sw = Stopwatch.StartNew(); var snap1 = Scanner.Snapshot(dir); var t1 = sw.ElapsedMilliseconds;
    sw.Restart(); var snap2 = Scanner.Snapshot(dir); var t2 = sw.ElapsedMilliseconds;
    Check(Scanner.Diff(snap1, snap2).Count == 0, $"{N} ファイルの走査（stat のみ）: 初回 {t1} ms、2 回目 {t2} ms、差分なし");
    File.AppendAllText(Path.Combine(dir, "features", "X00000.yml"), "# 手で追記\n");            // 手編集
    File.Delete(Path.Combine(dir, "changes", "X00001.yml"));                                           // pull で削除
    File.WriteAllText(Path.Combine(dir, "changes", "X99999.yml"), "id: \"X99999\"\n");                 // pull で追加
    var snap3 = Scanner.Snapshot(dir); var d = Scanner.Diff(snap2, snap3);
    Check(d.Count == 3 && d.Any(x => x.StartsWith("changed ")) && d.Any(x => x.StartsWith("removed ")) && d.Any(x => x.StartsWith("added ")), $"変更・削除・追加を検知: {string.Join(" / ", d)}");
    // 内容ハッシュまで見るコスト（mtime が変わったファイルだけ読む運用の上限として、全件を読む場合）
    sw.Restart(); long bytes = 0; foreach (var f in Directory.EnumerateFiles(dir, "*.yml", SearchOption.AllDirectories)) bytes += SHA256.HashData(File.ReadAllBytes(f)).Length; var t3 = sw.ElapsedMilliseconds;
    Console.WriteLine($"     参考: 全 {N} ファイルを読んでハッシュ化 {t3} ms");
}

// ---------------------------------------------------------------- 6. コスト（fsync あり）
Console.WriteLine("6. 書き込みのコスト（ジャーナル + fsync + 置き換え）");
{
    var dir = Path.Combine(work, "cost"); Directory.CreateDirectory(dir);
    foreach (var n in new[] { 1, 5, 20 })
    {
        var store = new Store(dir); var times = new List<double>();
        for (int rep = 0; rep < 20; rep++)
        {
            var ch = Enumerable.Range(0, n).Select(i => { var rel = $"f{i}.yml"; var f = Path.Combine(dir, rel); var old = File.Exists(f) ? File.ReadAllBytes(f) : null; return new Change(rel, Encoding.UTF8.GetBytes($"rep {rep} #{i}\n"), Store.HashOf(old)); }).ToList();
            var sw = Stopwatch.StartNew(); store.Apply(ch); times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort(); Console.WriteLine($"     {n,2} ファイル: 中央値 {times[times.Count / 2]:0.0} ms、最大 {times[^1]:0.0} ms");
    }
}

Console.WriteLine(failures == 0 ? "\nすべて OK" : $"\nNG {failures} 件");
return failures == 0 ? 0 : 1;

// ================================================================ 部品
record Change(string Rel, byte[]? NewContent, string? ExpectedOldHash);   // NewContent null = 削除。ExpectedOldHash null = 存在しないはず
class SimulatedCrash : Exception { }
class ConflictException(string rel) : Exception($"他で変更されている: {rel}");
class LockBusyException(string holder) : Exception($"台帳は使用中: {holder}") { public string Holder { get; } = holder; }

class Store(string root)
{
    public int CrashAt = -1; public int LockTimeoutMs = 5000;
    public bool CommittedBeforeCrash; public string CrashLabel = "";
    int step; bool committed;
    void Step(string label) { if (step++ == CrashAt) { CommittedBeforeCrash = committed; CrashLabel = label; throw new SimulatedCrash(); } }
    string P(string rel) => Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
    public static string HashOf(byte[]? b) => b is null ? "absent" : Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    // 操作ごとの短いロック。OS のファイルロック（FileShare.None）なので、プロセスが落ちれば自動で解放される
    FileStream AcquireLock()
    {
        Directory.CreateDirectory(root); var sw = Stopwatch.StartNew(); var path = Path.Combine(root, ".lock");
        while (true)
        {
            try
            {
                var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                var info = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { pid = Environment.ProcessId, user = Environment.UserName, machine = Environment.MachineName, at = DateTime.Now.ToString("s") }));
                // 保持者の情報は別ファイルに書く（Windows は FileShare.None のロックファイルを他が読めないため）。表示専用で、生死の判断には使わない
                File.WriteAllBytes(Path.Combine(root, ".lock.info"), info); return fs;
            }
            catch (IOException)
            {
                if (sw.ElapsedMilliseconds > LockTimeoutMs)
                {
                    string holder = "(不明)"; try { holder = File.ReadAllText(Path.Combine(root, ".lock.info")); } catch { }
                    throw new LockBusyException(holder);
                }
                Thread.Sleep(10);
            }
        }
    }

    static void WriteDurable(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None); fs.Write(data); fs.Flush(true);   // fsync
    }

    void ApplyOne(Change c, string newFile)
    {
        var target = P(c.Rel);
        if (c.NewContent is null) { if (File.Exists(target)) File.Delete(target); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Move(newFile, target, overwrite: true);   // 同一ボリューム内の置き換え（NTFS では MoveFileEx(REPLACE_EXISTING) = 原子的）
    }

    public void Apply(List<Change> changes)
    {
        step = 0; committed = false;
        using var lk = AcquireLock(); Step("ロック取得");
        RecoverLocked(); Step("復旧の確認");
        // 照合: 読んだ時点の内容と今が同じか（手編集・git pull・他プロセスの更新）
        foreach (var c in changes)
        {
            var cur = File.Exists(P(c.Rel)) ? File.ReadAllBytes(P(c.Rel)) : null;
            if (HashOf(cur) != (c.ExpectedOldHash ?? "absent")) throw new ConflictException(c.Rel);
        }
        Step("照合");
        // 意図の記録: 新しい内容を全部ジャーナルに書いて fsync、最後に manifest を置き換えで確定（ここが確定点）
        var opId = Guid.NewGuid().ToString("N")[..8]; var jd = P($"journal/{opId}"); Directory.CreateDirectory(jd);
        for (int i = 0; i < changes.Count; i++) { if (changes[i].NewContent is { } nc) { WriteDurable(Path.Combine(jd, $"{i}.new"), nc); Step($"ジャーナル {i} 書き込み"); } }
        var manifest = changes.Select((c, i) => new { rel = c.Rel, @new = c.NewContent is null ? null : $"{i}.new", newHash = HashOf(c.NewContent) }).ToList();
        WriteDurable(Path.Combine(jd, "manifest.tmp"), JsonSerializer.SerializeToUtf8Bytes(manifest)); Step("manifest 書き込み");
        File.Move(Path.Combine(jd, "manifest.tmp"), Path.Combine(jd, "manifest.json")); committed = true; Step("確定");
        // 反映（途中で落ちても、次回の復旧が残りを反映する）
        for (int i = 0; i < changes.Count; i++)
        {
            var tmp = changes[i].NewContent is null ? "" : Path.Combine(jd, $"{i}.new");
            ApplyOne(changes[i], tmp); Step($"反映 {i}");
        }
        Directory.Delete(jd, true); Step("ジャーナル削除");
    }

    public void Recover() { using var lk = AcquireLock(); RecoverLocked(); }

    void RecoverLocked()
    {
        var jroot = P("journal"); if (!Directory.Exists(jroot)) return;
        foreach (var jd in Directory.GetDirectories(jroot))
        {
            var mf = Path.Combine(jd, "manifest.json");
            if (File.Exists(mf))   // 確定済み: ロールフォワード（冪等）
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(mf));
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    var rel = e.GetProperty("rel").GetString()!; var target = P(rel); var nf = e.GetProperty("new").GetString();
                    if (nf is null) { if (File.Exists(target)) File.Delete(target); continue; }
                    var src = Path.Combine(jd, nf);
                    if (File.Exists(src)) { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(src, target, overwrite: true); }
                    // src が無ければ反映済み（置き換えで消えた）
                }
            }
            Directory.Delete(jd, true);   // 未確定: 何も反映していないので捨てる
        }
        foreach (var t in Directory.EnumerateFiles(root, "*.tmp", SearchOption.AllDirectories)) File.Delete(t);
    }
}

static class Scanner
{
    public static Dictionary<string, (long Size, long Ticks)> Snapshot(string dir) =>
        new DirectoryInfo(dir).EnumerateFiles("*.yml", SearchOption.AllDirectories).ToDictionary(f => Path.GetRelativePath(dir, f.FullName).Replace('\\', '/'), f => (f.Length, f.LastWriteTimeUtc.Ticks));
    public static List<string> Diff(Dictionary<string, (long, long)> a, Dictionary<string, (long, long)> b)
    {
        var r = new List<string>();
        foreach (var (k, v) in b) { if (!a.TryGetValue(k, out var o)) r.Add("added " + k); else if (!o.Equals(v)) r.Add("changed " + k); }
        foreach (var k in a.Keys) if (!b.ContainsKey(k)) r.Add("removed " + k);
        return r;
    }
}

static class Worker
{
    public static int Run(string dir, int n, string name)
    {
        var store = new Store(dir) { LockTimeoutMs = 20000 };
        if (n < 0) { var fs = new FileStream(Path.Combine(dir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); File.WriteAllText(Path.Combine(dir, ".lock.info"), $"{{\"pid\":{Environment.ProcessId},\"name\":\"{name}\"}}"); Console.WriteLine("locked"); Thread.Sleep(60000); return 0; }
        int retries = 0, done = 0;
        while (done < n)
        {
            var f = Path.Combine(dir, "counter.yml");
            var read = File.ReadAllBytes(f); var v = int.Parse(Encoding.UTF8.GetString(read).Trim());      // ロックの外で読む（画面が開いたときに読むのと同じ）
            try { store.Apply(new() { new Change("counter.yml", Encoding.UTF8.GetBytes($"{v + 1}\n"), Store.HashOf(read)) }); done++; }
            catch (ConflictException) { retries++; }                                                       // 他が先に更新した: 読み直してやり直す
        }
        Console.WriteLine(retries);
        return 0;
    }
}
