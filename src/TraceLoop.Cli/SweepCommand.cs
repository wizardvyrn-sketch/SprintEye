using System.Diagnostics;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace sweep</c>: 台帳全体の点検（spec 04 §4.6）。① 検査（<c>trace check</c> と同じ）② 索引と、<c>--reverse</c> のときソースの解析のやり直し（前回との違いを出す）
/// ③ 点検の指摘（記録どうしの食い違い・放置・やり忘れ、ソースとの照合）。何も書かない（索引と解析結果の控えは作り直せる控え）。
/// 出力には ID と状態が入る（題名・本文は入れない）。ログには種類ごとの件数だけ。
/// </summary>
static class SweepCommand
{
    public static int Run(string? ledgerFlag, bool reverse, int days, string min, CmdCtx c)
    {
        var floor = min.ToLowerInvariant() switch { "warning" => Severity.Warning, "info" => Severity.Info, _ => (Severity?)null };
        if (floor is null) { c.Err.WriteLine($"E_BAD_REQUEST: --min は warning / info のどちらかです（{min}）"); return TraceApp.Usage; }
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var sw = Stopwatch.StartNew();

        var snap = LedgerStore.Load(dir);
        c.Out.WriteLine($"台帳: {dir}" + (snap.Config is { } cfg0 ? $"（system: {cfg0.System}）" : ""));

        // ① 検査
        var diags = LedgerValidator.Check(snap);
        int errors = diags.Count(d => d.Severity == Severity.Error), warnings = diags.Count(d => d.Severity == Severity.Warning);
        c.Out.WriteLine($"① 検査: エラー {errors}・警告 {warnings}・情報 {diags.Count(d => d.Severity == Severity.Info)}" + (errors + warnings > 0 ? "（詳しくは trace check）" : ""));
        foreach (var d in diags.Where(d => d.Severity == Severity.Error)) c.Out.WriteLine($"   エラー {d.Code} {d.Where}{(d.Path.Length > 0 ? "  " + d.Path : "")}: {d.Message}");
        if (!snap.Loadable || snap.Config is not { } cfg)
        {
            c.Out.WriteLine(snap.NewerSchema ? "   この台帳の schema はこのツールより新しいため、点検できません（読み取り専用）" : "   台帳を読めないので、これ以上は点検できません（原因は trace check）");
            return TraceApp.CheckFailed;
        }

        // ② 索引と解析（解析は前回と比べる）
        var before = new Dictionary<string, AnalysisView>();
        if (reverse)
            try { foreach (var kv in SweepAnalysis.Load(new LedgerIndex(dir), cfg, snap.Local)) before[kv.Key] = kv.Value; }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { /* 索引が無い・壊れている。前回との比較を省く（scan が作り直す） */ }
        c.Out.WriteLine(reverse ? "② 索引とソースの解析（やり直し）:" : "② 索引:");
        var scanRc = Commands.Scan(ledgerFlag, false, reverse, c);

        IReadOnlyDictionary<string, AnalysisView> analysis = new Dictionary<string, AnalysisView>();
        try
        {
            analysis = SweepAnalysis.Load(new LedgerIndex(dir), cfg, snap.Local);
            if (reverse)
                foreach (var kv in analysis)
                {
                    var (a, r, ch) = SweepAnalysis.Diff(before.GetValueOrDefault(kv.Key), kv.Value);
                    c.Out.WriteLine(before.ContainsKey(kv.Key) ? $"   前回の解析との違い（root {kv.Key}）: 記号 +{a}・−{r}・本体が変わった {ch}" : $"   前回の解析はありませんでした（root {kv.Key}）: 記号 {a}");
                }
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { c.Out.WriteLine("   解析結果を読めませんでした。ソースとの照合は省きます"); }
        if (!reverse && analysis.Count == 0) c.Out.WriteLine("   ソースの解析結果がありません（ソースとの照合は `trace sweep --reverse`）");

        // ③ 点検の指摘
        var today = DateOnly.FromDateTime(c.Clock.GetLocalNow().DateTime);
        var findings = LedgerSweep.Run(snap, today, days, analysis);
        var shown = findings.Where(f => f.Severity <= floor).ToList();
        c.Out.WriteLine($"③ 点検: {findings.Count} 件（警告 {findings.Count(f => f.Severity == Severity.Warning)}・情報 {findings.Count(f => f.Severity == Severity.Info)}）");
        foreach (var (code, label) in LedgerSweep.Kinds)
        {
            var group = shown.Where(f => f.Code == code).ToList();
            if (group.Count == 0) continue;
            c.Out.WriteLine($"  ■ {label}（{group.Count} 件）");
            foreach (var f in group)
            {
                c.Out.WriteLine($"    {(f.Severity == Severity.Warning ? "警告" : "情報")}  {f.Message}");
                if (f.Suggest is not null) c.Out.WriteLine($"          → {f.Suggest}");
            }
        }
        if (findings.Count == 0) c.Out.WriteLine("  指摘はありません");
        c.Log.Write(new SweepRunEvent(LedgerSweep.Counts(findings), reverse, sw.ElapsedMilliseconds));
        // 点検の終了コードは検査のエラーだけで決める（root のソースに届かないことは、②の出力と標準エラーに出るが、点検の失敗にはしない）
        _ = scanRc;
        return errors > 0 ? TraceApp.CheckFailed : TraceApp.Ok;
    }
}
