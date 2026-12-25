using System.Diagnostics;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Impact;

/// <summary>洗い出しを始められない理由（コードは契約・CLI と同じ <c>E_BAD_REQUEST</c> / <c>E_NOT_FOUND</c>）。
/// <see cref="NoMatch"/> は「起点に合う関数が無い」「解析結果が無い」の類（CLI は検査失敗の終了コードにする）。</summary>
public sealed class ImpactRunException(string code, string message, bool noMatch = false) : Exception(message)
{
    public const string BadRequest = "E_BAD_REQUEST";
    public const string NotFound = "E_NOT_FOUND";
    public string Code { get; } = code;
    public bool NoMatch { get; } = noMatch;
}

/// <summary>洗い出しの実行の設定（CLI の <c>--comments</c>・<c>--no-cochange</c>・<c>--at</c>・<c>--with-tests</c>）。</summary>
public sealed record ImpactRunOptions(bool Comments = false, bool NoCochange = false, string? At = null, bool WithTests = false);

/// <summary>変更要求に記録した 1 回の洗い出しの結果。</summary>
public sealed record ImpactRunOutcome(long Run, int Total, int Budget, int Stored, string Level, string Root, string CochangeNote);

/// <summary>
/// 0.80A: 洗い出しの実行（起点の解決・順位づけ・変更要求への記録・候補の保存）。CLI の <c>trace impact</c> と、画面の「洗い出しをやり直す」（<c>impact.run</c>）が同じここを通る。
/// 候補は下書き（対象かどうかは人が振り分けで決める）。ログには件数だけ（関数名は書かない）。
/// </summary>
public static class ImpactRunner
{
    /// <summary>振り分けで「もっと見る」ができるよう、予算の 3 倍（最低 60 件）まで候補を保存する。</summary>
    public static int KeepCount(int budget) => Math.Max(60, budget * 3);

    /// <summary>
    /// 起点を解決する。<paramref name="start"/> と <paramref name="featureIds"/> が空で <paramref name="crId"/> があれば、変更要求に記録した起点を使う（<paramref name="persistStarts"/> に返す）。
    /// 機能の起点は、確定した機能の範囲（解析の関数）に広げる。
    /// </summary>
    public static ImpactStart ResolveStarts(LedgerSnapshot? snap, AnalysisGraph graph, ImpactStart start, List<string> featureIds, string? crId, out List<StartSpec>? persistStarts)
    {
        persistStarts = null;
        var exact = new List<string>(start.ExactSymbols);
        var kws = new List<string>(start.Keywords);
        if (featureIds.Count == 0 && start.IsEmpty && crId is not null)
        {
            if (snap is null || !snap.ChangeRequests.TryGetValue(crId, out var crec)) throw new ImpactRunException(ImpactRunException.NotFound, $"変更要求が台帳にありません: {crId}");
            persistStarts = [.. crec.Starts];
            foreach (var sp in crec.Starts)
            {
                if (sp.Kind == StartKind.Feature && sp.Feature is { } fid) featureIds.Add(fid);
                else if (sp.Kind == StartKind.Keyword && sp.Keyword is { } kw) kws.Add(kw);
                else if (sp.Kind == StartKind.Function && sp.Anchor?.Symbol is { } sym) exact.Add(sym);
            }
            if (persistStarts.Count == 0) throw new ImpactRunException(ImpactRunException.BadRequest, $"{crId} には起点が記録されていません。-k / --fn / --feature で起点を指定してください");
        }
        foreach (var fid in featureIds)
        {
            if (snap is null) throw new ImpactRunException(ImpactRunException.BadRequest, "--feature は台帳の解析結果を使うときだけ指定できます");
            if (!snap.Features.TryGetValue(fid, out var feat)) throw new ImpactRunException(ImpactRunException.NotFound, $"機能が台帳にありません: {fid}");
            var fs = FeatureCandidates.Resolve(feat, graph);
            if (fs.Count == 0) throw new ImpactRunException(ImpactRunException.NotFound, $"{fid} の範囲に、解析結果の関数がありません（解析が古いか、範囲が空です）");
            exact.AddRange(fs);
        }
        return start with { Keywords = kws, Exact = exact.Distinct(StringComparer.Ordinal).ToList() };
    }

    /// <summary>共変更（git の履歴）の信号。使えないときは null と理由（黙って外さない: 理由は <paramref name="note"/> の関数で読む）。</summary>
    public static Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, double>>? Cochange(AnalysisGraph graph, string? rootDir, ImpactRunOptions o, out Func<string> note)
    {
        var text = "";
        note = () => text;
        if (o.NoCochange) { text = "共変更: 使わない（--no-cochange）"; return null; }
        if (rootDir is null || !Directory.Exists(rootDir)) { text = "共変更: ソースの場所に届かないので使わない"; return null; }
        var exts = graph.Symbols.Select(s => Path.GetExtension(s.File)).Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files =>
        {
            var cc = GitCochange.Compute(rootDir, o.At, files, f => exts.Contains(Path.GetExtension(f)));
            text = cc is null ? "共変更: git の履歴を読めないので使わない" : "共変更: git の履歴から";
            return cc ?? new Dictionary<string, double>();
        };
    }

    /// <summary>
    /// 洗い出しの実行を変更要求に記録し、候補を SQLite に保存する（振り分けの入力）。記録の失敗は Core の例外（<see cref="LedgerException"/>）のまま、
    /// 候補の保存の失敗は SQLite / IO の例外のまま投げる（呼ぶ側が利用者向けの文にする）。
    /// </summary>
    public static long Record(LedgerSession session, LedgerIndex index, string crId, AnalysisState st, AnalysisGraph graph, ImpactStart start, ImpactResult res, string rootName,
        IReadOnlyList<string> featureIds, IReadOnlyList<StartSpec>? fixedStarts, ImpactRunOptions o, DateTimeOffset now, bool? replaceStarts = null)
    {
        if (start.Files.Count > 0) throw new ImpactRunException(ImpactRunException.BadRequest, "--file の起点は変更要求への記録にまだ対応していません（--fn か -k を使ってください）");
        var fnSyms = graph.Symbols.Where(s => s.Kind == "関数" && s.Synthetic is not true && s.Generated is not true
            && start.Functions.Any(f => s.Symbol.Contains(f, StringComparison.OrdinalIgnoreCase))).OrderBy(s => s.Symbol, StringComparer.Ordinal).ToList();
        if (fnSyms.Count > 3) throw new ImpactRunException(ImpactRunException.BadRequest, $"--fn が {fnSyms.Count} 件の関数に合います。起点として記録できるのは 3 件までです（もっと絞るか、-k の語にしてください）");
        var starts = new List<StartSpec>();
        if (fixedStarts is not null) starts.AddRange(fixedStarts);   // 変更要求に記録済みの起点をそのまま使う
        else
        {
            starts.AddRange(featureIds.Select(f => new StartSpec(StartKind.Feature, f, null, null)));
            starts.AddRange(start.Keywords.Select(k => new StartSpec(StartKind.Keyword, null, k, null)));
            starts.AddRange(fnSyms.Select(s => new StartSpec(StartKind.Function, null, null, new Anchor { Root = rootName, File = s.File, Kind = AnchorKind.Function, Symbol = s.Symbol, Hash = s.Hash })));
        }

        var w = ImpactWeights.Default;
        var prm = ImpactOps.ParamsDigest("default/2", ("name", w.Name.ToString()), ("body", w.Body.ToString()), ("graph", w.Graph.ToString()), ("tp", w.Tp.ToString()), ("fl", w.Fl.ToString()),
            ("data", w.Data.ToString()), ("types", w.Types.ToString()), ("hub", w.Hub.ToString()), ("wire", w.Wire.ToString()), ("cc", w.Cc.ToString()),
            ("budget", "20%/60"), ("maxdist", ImpactEngine.MaxDistance.ToString()), ("hubdeg", ImpactEngine.HubInDegree.ToString()), ("comments", o.Comments.ToString()), ("cochange", (!o.NoCochange).ToString()), ("tests", o.WithTests ? "in" : "apart"));   // default/2（0.89A）: テストの関数は予算の席を使わない
        var level = Jp.TryParse<InputLevel>(st.Level, out var lv) ? lv : InputLevel.Poor;
        var missing = new List<string>();
        if (st.InputJson is { } ij)
            try { missing = System.Text.Json.JsonSerializer.Deserialize<AnalysisInput>(ij)?.Projects.Where(p => p.Unresolved > 0).Select(p => p.Name).ToList() ?? []; }
            catch (System.Text.Json.JsonException) { }
        var vcs = Jp.TryParse<Vcs>(st.Vcs, out var vv) ? vv : Vcs.None;
        var positive = res.Ranked.Count(x => x.Score > 0);
        var rec = new ImpactOps.RunRecord(starts, new SourceVersion(rootName, vcs, st.Rev, st.Dirty, st.Tree), new AnalyzerInfo(st.AnalyzerId, st.AnalyzerVersion, null),
            new RulesInfo("default/2", prm), new InputInfo(level, st.Calls, st.Unresolved, missing),
            new ResultInfo(positive, res.Budget, ImpactOps.Digest(res.Candidates.Select(x => x.Symbol.Symbol))),
            ReplaceStarts: replaceStarts ?? fixedStarts is null);   // 人が起点を指定した実行は、変更要求の起点も置き換える [仮案-67]
        var run = ImpactOps.RecordRun(session, crId, rec);
        var rows = res.Ranked.Take(KeepCount(res.Budget)).Select(x => new CandidateRow(crId, run, x.Rank, rootName, x.Symbol.Symbol, x.Symbol.File, x.Symbol.Hash, Math.Round(x.Score, 3), x.Dist, x.InBudget, ImpactEngine.Why(x),
            System.Text.Json.JsonSerializer.Serialize(x.Contributions.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 3))))).ToList();
        index.StoreCandidates(crId, run, rows, now);
        return run;
    }

    /// <summary>
    /// 0.81A: 画面が組み立てた起点を確かめて整える。語は前後の空白を除いて 2 文字以上、機能は台帳にあるもの、関数は変更要求に記録済みの起点にあるものだけ
    /// （画面は関数を足せない。CLI の --fn で指定したものを外すことだけできる）。重なりは 1 つに。0 件・合わないものは理由つきで断る。
    /// </summary>
    public static List<StartSpec> NormalizeStarts(LedgerSnapshot snap, ChangeRequest cr, IReadOnlyList<StartSpec> given)
    {
        var res = new List<StartSpec>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in given)
        {
            StartSpec x;
            switch (s.Kind)
            {
                case StartKind.Keyword:
                    var kw = s.Keyword?.Trim() ?? "";
                    if (kw.Length < 2) throw new ImpactRunException(ImpactRunException.BadRequest, $"起点の語は 2 文字以上にしてください（「{kw}」）");
                    x = new StartSpec(StartKind.Keyword, null, kw, null);
                    break;
                case StartKind.Feature:
                    if (s.Feature is not { } fid || !snap.Features.ContainsKey(fid)) throw new ImpactRunException(ImpactRunException.NotFound, $"機能が台帳にありません: {s.Feature}");
                    x = new StartSpec(StartKind.Feature, fid, null, null);
                    break;
                default:
                    var sym = s.Anchor?.Symbol;
                    x = cr.Starts.FirstOrDefault(c => c.Kind == StartKind.Function && c.Anchor?.Symbol == sym && sym is not null)
                        ?? throw new ImpactRunException(ImpactRunException.BadRequest, $"関数の起点は、変更要求に記録済みのものだけ指定できます（画面からは足せません。CLI の --fn を使います）: {sym}");
                    break;
            }
            if (seen.Add(ImpactOps.DescribeStarts([x]).ToLowerInvariant())) res.Add(x);
        }
        if (res.Count == 0) throw new ImpactRunException(ImpactRunException.BadRequest, "起点がありません。語か機能を 1 つ以上指定してください");
        return res;
    }

    /// <summary>
    /// 変更要求の洗い出しを画面から実行する（<c>impact.run</c>）。<paramref name="starts"/> が null なら記録した起点でやり直す（<c>trace impact --cr &lt;ID&gt;</c> を起点なしで呼ぶのと同じ）、
    /// 指定があればその起点で洗い出し、変更要求の起点も置き換える（CLI で起点を指定したのと同じ。0.81A [仮案-67]）。
    /// 解析結果のある最初の root を使う。閉じた変更要求・起点の無い変更要求・解析の無い台帳・起点に合う関数が無いときは理由つきで断り、何も書かない。
    /// </summary>
    public static ImpactRunOutcome RunForCr(string ledgerDir, string crId, LedgerSession session, TimeProvider? clock = null, TraceLog? log = null, ImpactRunOptions? options = null,
        IReadOnlyList<StartSpec>? starts = null)
    {
        var o = options ?? new ImpactRunOptions();
        var sw = Stopwatch.StartNew();
        var snap = LedgerStore.Load(ledgerDir);
        if (snap.Config is not { } cfg) throw new ImpactRunException(ImpactRunException.BadRequest, "ledger.yml を読めません（`trace check` で原因を確認してください）");
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new ImpactRunException(ImpactRunException.NotFound, $"変更要求が台帳にありません: {crId}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new ImpactRunException(ImpactRunException.BadRequest, $"{crId} は{Jp.Name(cr.Status)}です。洗い出し・振り分けはできません");
        var given = starts is null ? null : NormalizeStarts(snap, cr, starts);
        if (given is null && cr.Starts.Count == 0) throw new ImpactRunException(ImpactRunException.BadRequest, $"{crId} には起点が記録されていません。起点（語・機能）を指定して洗い出してください");
        var index = new LedgerIndex(ledgerDir);
        var root = cfg.Roots.FirstOrDefault(x => index.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault()
            ?? throw new ImpactRunException(ImpactRunException.NotFound, "root が見つかりません");
        var st = index.GetAnalysisState(root.Name);
        if (st is null || index.LoadGraph(root.Name) is not { } graph)
        {
            log?.Write(new ImpactDoneEvent(LogRootName.From(root.Name), 0, 0, 0, 0, sw.ElapsedMilliseconds, LogOutcome.Error));
            throw new ImpactRunException(ImpactRunException.NotFound, $"root {root.Name} の解析結果がありません。先に `trace scan --reverse` を実行してください", noMatch: true);
        }
        var rootDir = snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path;
        List<StartSpec> recordStarts;
        ImpactStart start;
        if (given is null)
        {
            start = ResolveStarts(snap, graph, new ImpactStart([], [], []), [], crId, out var persist);
            recordStarts = persist!;
        }
        else
        {
            var kws = given.Where(s => s.Kind == StartKind.Keyword).Select(s => s.Keyword!).ToList();
            var exact = given.Where(s => s.Kind == StartKind.Function).Select(s => s.Anchor!.Symbol!).ToList();
            var fids = given.Where(s => s.Kind == StartKind.Feature).Select(s => s.Feature!).ToList();
            start = ResolveStarts(snap, graph, new ImpactStart(kws, [], [], exact), fids, crId, out _);
            recordStarts = given;
        }
        var cochange = Cochange(graph, rootDir, o, out var note);
        var res = ImpactEngine.Rank(graph, start, null, cochange, o.Comments);
        log?.Write(new ImpactDoneEvent(LogRootName.From(root.Name), res.Total, res.AllStarts, res.Budget, 0, sw.ElapsedMilliseconds, res.AllStarts == 0 ? LogOutcome.Error : LogOutcome.Ok));
        if (res.AllStarts == 0)
            throw new ImpactRunException(ImpactRunException.NotFound, given is null ? "記録した起点に合う関数がありません（解析が古いか、起点の語が合いません）。起点を指定し直してください" : "起点に合う関数がありません。語を変えるか、機能を起点にしてください", noMatch: true);
        var fidsAll = recordStarts.Where(s => s.Kind == StartKind.Feature && s.Feature is not null).Select(s => s.Feature!).ToList();
        var run = Record(session, index, crId, st, graph, start, res, root.Name, fidsAll, recordStarts, o, (clock ?? AmbientClock.Default).GetLocalNow(), replaceStarts: given is not null);
        return new ImpactRunOutcome(run, res.Total, res.Budget, Math.Min(res.Ranked.Count, KeepCount(res.Budget)), st.Level, root.Name, note());
    }
}
