using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TraceLoop.Core.Index;
using TraceLoop.Core.Logging;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>1 つの操作の文脈（誰がいつ、操作 ID）。操作 ID は履歴の ref（<c>op:&lt;8 桁&gt;</c>）とログの op（spec 08）で共通。</summary>
public sealed record OpContext(string OpId, string User, DateTimeOffset Now)
{
    public string At => Now.ToString("yyyy-MM-dd'T'HH:mm:sszzz");
    public Stamp Stamp => new(User, At);
}

/// <summary>1 つの操作が書く内容。記録の入れ替え（Put）と、確定する前の検査のための「操作後の状態」を作る。</summary>
public sealed class OpPlan
{
    readonly List<(string Rel, YNode? Content)> _writes = [];
    readonly List<Action<LedgerSnapshot>> _apply = [];
    readonly List<string> _ids = [];

    /// <summary>この操作が書いた記録の ID（ログの ids）。</summary>
    public IReadOnlyList<string> Ids => _ids;

    public static string RelOf(Entity e) => e switch
    {
        Feature => $"features/{e.Id}.yml",
        TestItem => $"tests/{e.Id}.yml",
        ChangeRequest => $"changes/{e.Id}.yml",
        Discussion => $"discussions/{e.Id}.yml",
        _ => throw new ArgumentException("未知の記録の種類"),
    };

    public void Put(Entity e)
    {
        YMap content = e switch
        {
            Feature f => LedgerCodec.Write(f),
            TestItem t => LedgerCodec.Write(t),
            ChangeRequest c => LedgerCodec.Write(c),
            Discussion q => LedgerCodec.Write(q),
            _ => throw new ArgumentException("未知の記録の種類"),
        };
        var rel = RelOf(e);
        _ids.Add(e.Id);
        _writes.Add((rel, content));
        _apply.Add(s =>
        {
            s.PresentIds.Add(e.Id);
            s.FileOf[e.Id] = rel;
            switch (e)
            {
                case Feature f: s.Features[f.Id] = f; break;
                case TestItem t: s.TestItems[t.Id] = t; break;
                case ChangeRequest c: s.ChangeRequests[c.Id] = c; break;
                case Discussion q: s.Discussions[q.Id] = q; break;
            }
        });
    }

    public void Put(Seq seq)
    {
        _writes.Add(("seq.yml", LedgerCodec.Write(seq)));
        _apply.Add(s => s.Seq = seq);
    }

    internal void ApplyTo(LedgerSnapshot s) { foreach (var a in _apply) a(s); }

    internal List<FileChange> ToChanges(LedgerSnapshot read) =>
    [.. _writes.Select(w => new FileChange(w.Rel, System.Text.Encoding.UTF8.GetBytes(YamlCodec.Write(w.Content!)), read.FileHash.TryGetValue(w.Rel, out var h) ? h : null))];
}

/// <summary>
/// 台帳への書き込み操作を実行する（spec 03 §3.6.13）。流れ: 読む → 操作を組み立てる → <b>操作後の状態を検査</b>（新しい違反があれば何も書かない）→ 原子的に書く。
/// 読んだ後に他で変わっていたら（競合）読み直して組み立て直す（最大 <see cref="MaxRetries"/> 回）。
/// </summary>
public sealed class LedgerSession(string dir, TimeProvider? clock = null, Func<string>? opIdFactory = null, Func<string?>? userName = null, TraceLog? log = null)
{
    public int MaxRetries { get; set; } = 3;
    /// <summary>書き込みのあとに索引（SQLite）を更新するか。索引がまだ無いときは作らない（`trace scan` が作る）。落ちても次回の走査で追いつくので、失敗しても操作は失敗にしない。</summary>
    public bool UpdateIndex { get; set; } = true;
    public string Dir { get; } = dir;
    public LedgerFileStore Store { get; } = new(dir) { Log = log ?? TraceLog.Off };
    readonly TraceLog _log = log ?? TraceLog.Off;

    readonly TimeProvider _clock = clock ?? AmbientClock.Default;
    readonly Func<string> _opId = opIdFactory ?? (() => Guid.NewGuid().ToString("N")[..8]);

    public T Run<T>(LogOpType type, Func<LedgerSnapshot, OpContext, (OpPlan Plan, T Result)> build, bool backup = false)
    {
        Store.Now = () => _clock.GetLocalNow();
        Store.BackupName = backup ? type.ToString().ToLowerInvariant() : null;
        var sw = Stopwatch.StartNew();
        string? opId = null;
        var ids = new List<LogId>();
        try
        {
            var (result, written) = RunCore(type, build, ref opId, ids);
            _log.Write(new LedgerOpEvent(type, ids, written, LogOutcome.Ok, sw.ElapsedMilliseconds) { Op = opId });
            return result;
        }
        catch (LedgerException e)
        {
            _log.Write(new LedgerOpEvent(type, ids, 0, LogOutcome.Error, sw.ElapsedMilliseconds, LogCode.From(e.Code)) { Op = opId });
            throw;
        }
    }

    /// <summary>
    /// 0.81B: ID を払い出せないほど seq.yml が読めないか。読み込みの時点で見たことだけで決める（あとからファイルの有無を見直さない。
    /// 他のプロセスが読み込みの直後に seq.yml を初めて作っても、それは「読めない」ではない）。
    /// </summary>
    internal static bool SeqUnusable(LedgerSnapshot snap) =>
        snap.SeqUnreadable || snap.Diags.Any(d => d.Code == "E_YAML" && d.File == "seq.yml");

    void RefreshIndexAfterWrite()
    {
        if (!UpdateIndex) return;
        var index = new LedgerIndex(Dir);
        if (!index.Exists) return;
        Store.StepHook?.Invoke("index");   // 故障の注入: YAML は反映したが、索引はまだ（間で落ちた状態。次回の走査で追いつく）
        try { index.Refresh(quiet: true); }
        catch (Exception e) when (e is SqliteException or IOException) { /* 索引は作り直せる控え。次回の走査で追いつく */ }
    }

    (T Result, int Written) RunCore<T>(LogOpType type, Func<LedgerSnapshot, OpContext, (OpPlan Plan, T Result)> build, ref string? opIdOut, List<LogId> ids)
    {
        for (int attempt = 0; ; attempt++)
        {
            var snap = LedgerStore.Load(Dir);
            if (snap.NewerSchema) throw new LedgerReadOnlyException($"台帳の schema がこのツールより新しいため、書き込めません（読み取り専用）: {Dir}");
            if (snap.Config is null) throw new LedgerInvalidException("ledger.yml を読めないため書き込めません（`trace check` で原因を確認してください）", snap.Diags);
            if (SeqUnusable(snap))
                throw new LedgerInvalidException("seq.yml を読めないため、ID を払い出せません（`trace check` で原因を確認してください）", snap.Diags);

            var ctx = new OpContext(_opId(), userName?.Invoke() ?? snap.Local?.UserName ?? Environment.UserName, _clock.GetLocalNow());
            opIdOut = ctx.OpId;
            var (plan, result) = build(snap, ctx);
            ids.Clear();
            foreach (var id in plan.Ids) if (LogId.TryFrom(id, out var lid)) ids.Add(lid);

            // 書く前に、操作後の状態を検査する。この操作で増えるエラーがあれば、何も書かない
            var after = snap.Clone();
            plan.ApplyTo(after);
            static string Key(Diag d) => $"{d.Code}|{d.File}|{d.Path}|{d.Message}";
            var before = LedgerValidator.Validate(snap).Where(d => d.Severity == Severity.Error).Select(Key).ToHashSet();
            var added = LedgerValidator.Validate(after).Where(d => d.Severity == Severity.Error && !before.Contains(Key(d))).ToList();
            if (added.Count > 0) throw new LedgerInvalidException($"この操作は台帳の検査に違反するため、何も書きませんでした（{string.Join(" / ", added.Take(3).Select(d => d.Message))}）", added);

            try
            {
                var applied = Store.Apply(plan.ToChanges(snap), ctx.OpId);
                RefreshIndexAfterWrite();
                return (result, applied.Written + applied.Deleted);
            }
            catch (LedgerConflictException) when (attempt < MaxRetries)
            {
                // 他で変わっていた: 読み直して組み立て直す
            }
        }
    }
}
