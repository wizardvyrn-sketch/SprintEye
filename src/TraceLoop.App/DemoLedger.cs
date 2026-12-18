using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Import;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.App;

/// <summary>
/// 見本の台帳（架空）を一時の場所に作る: samples/ledger-focuscoach の複製 + samples/csharp-mini を解析した結果 + samples/qa の Q&amp;A 表の取り込み。
/// 画面を実データなしで試す・窓の自己検査（selftest）に使う。元のサンプルは書き換えない。
/// </summary>
internal static class DemoLedger
{
    public static string? FindRepoRoot(string? hint)
    {
        foreach (var start in new[] { hint, AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
            for (var d = start is null ? null : new DirectoryInfo(start); d is not null; d = d.Parent)
                if (Directory.Exists(Path.Combine(d.FullName, "samples", "ledger-focuscoach"))) return d.FullName;
        return null;
    }

    /// <summary>
    /// 見本の台帳を作る。<paramref name="at"/> が無ければ一時の場所に。0.83A [仮案-70]: あればそこに（<see cref="Bridge.DemoFolder"/> の規則で空にしてから。
    /// 断る理由があれば <see cref="IOException"/>）。作ったフォルダには印を置く（次の demo が消して作り直してよい印）。
    /// </summary>
    public static string Create(string repoRoot, string? at = null)
    {
        var dir = at is null ? Path.Combine(Path.GetTempPath(), "traceloop-demo-" + Guid.NewGuid().ToString("N")[..8]) : Path.GetFullPath(at);
        if (at is not null && Bridge.DemoFolder.Prepare(dir) is { } refused) throw new IOException(refused);
        Copy(Path.Combine(repoRoot, "samples", "ledger-focuscoach"), dir);
        Bridge.DemoFolder.Mark(dir);
        var src = Path.Combine(repoRoot, "samples", "csharp-mini", "v1");
        File.WriteAllText(Path.Combine(dir, "local.yml"), $"roots:\n  app: \"{src.Replace("\\", "\\\\")}\"\n");
        var analysis = CSharpAnalyzer.Analyze("app", src, []);
        var index = new LedgerIndex(dir);
        index.StoreAnalysis(analysis, DateTimeOffset.Now, 0);
        var session = new LedgerSession(dir, userName: () => "demo");
        // 地図に泡が出るよう、解析が出した候補のうち 2 つを機能として確定し、1 つの関数を開発アイテムにしておく（残りの候補は画面で確定できる）
        var graph = index.LoadGraph("app")!;
        var cands = FeatureCandidates.Propose(graph);
        foreach (var (type, name) in new[] { ("MemoService", "メモの管理"), ("Program", "起動") })
            if (cands.FirstOrDefault(c => c.Type.EndsWith("." + type)) is { } c) FeatureOps.Accept(session, name, null, [FeatureOps.DraftOf(c, "app")]);
        if (graph.Symbols.FirstOrDefault(x => x.Symbol.Contains("MemoService.Search")) is { } fn)
            ImpactOps.Screen(session, "C2611_001", 1, [new ImpactOps.ScreenRequest(new Anchor { Root = "app", File = fn.File, Kind = AnchorKind.Function, Symbol = fn.Symbol, Hash = fn.Hash }, 0, "名前に起点の語", Decision.Target, null, "検索の条件を直す")]);
        // 0.80A: 振り分けのタブに候補が出るよう、C2611_001 に 2 回目の洗い出し（起点の語 memo）を記録し候補を保存する。
        // 見本の変更要求に記録した起点（F2611_001）は見本のソースに当たらないので、ここでは語を直接渡す。0.81A から、この記録で変更要求の起点も memo に置き換わる（[仮案-67]）ので、画面の「やり直す」は通る（実行 3）。
        var st = index.GetAnalysisState("app")!;
        var start = ImpactRunner.ResolveStarts(LedgerStore.Load(dir), graph, new ImpactStart(["memo"], [], []), [], "C2611_001", out _);
        var opts = new ImpactRunOptions(NoCochange: true);
        var res = ImpactEngine.Rank(graph, start, null, null, false);
        ImpactRunner.Record(session, index, "C2611_001", st, graph, start, res, "app", [], null, opts, DateTimeOffset.Now);
        var qa = Path.Combine(repoRoot, "samples", "qa");
        QaOps.Import(session, QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))),
            QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        return dir;
    }

    static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from)) Copy(d, Path.Combine(to, Path.GetFileName(d)));
    }
}
