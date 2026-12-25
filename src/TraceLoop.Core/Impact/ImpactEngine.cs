using System.Text;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;

namespace TraceLoop.Core.Impact;

// 洗い出し（spec 04 §4.3）: 起点から、変更の影響を受けそうな関数を順位づけて、予算の件数だけ候補にする。
// 解析部品の返す形（analysis/1）にだけ依存する（言語を足しても変えない）。式は試作 prototype/truth-spike/analyze_signals.py と同じ
// （信号ごとの寄与の和が score。同点は名前と無関係な固定のハッシュで崩す）。重みは手置き（検証で調整した値 [仮案-20] ほか）。

/// <summary>信号の重み。既定は検証の値（spec 04 §4.3・ground-truth-selection §5.6）。</summary>
public sealed record ImpactWeights(double Name = 10, double Body = 6, double Graph = 4, double Tp = 2, double Fl = 1, double Data = 1, double Types = 1, double Hub = 3, double Wire = 6, double Cc = 8)
{
    public static readonly ImpactWeights Default = new();
}

/// <summary>起点の指定。キーワード（関数の名前・本文に合う）、関数（記号に部分一致）、ファイル（パスに部分一致。そのファイルの関数すべて）。</summary>
public sealed record ImpactStart(IReadOnlyList<string> Keywords, IReadOnlyList<string> Functions, IReadOnlyList<string> Files, IReadOnlyList<string>? Exact = null)
{
    /// <summary>記号そのもので指す起点（確定した機能の範囲・変更要求に記録した関数）。</summary>
    public IReadOnlyList<string> ExactSymbols => Exact ?? [];
    public bool IsEmpty => Keywords.Count == 0 && Functions.Count == 0 && Files.Count == 0 && ExactSymbols.Count == 0;
}

/// <summary>順位づけた 1 件。<see cref="Contributions"/> は信号ごとの寄与（score はその和）。</summary>
public sealed record ImpactCandidate(AnalysisSymbol Symbol, int Rank, double Score, IReadOnlyDictionary<string, double> Contributions,
    int Dist, double Data, double Types, double Cc, bool NameHit, bool BodyHit, bool Wire, bool Hub, bool InBudget, bool IsTest = false);

public sealed record ImpactResult(int Total, int Budget, int NameStarts, int AllStarts, IReadOnlyList<string> StartFiles, IReadOnlyList<ImpactCandidate> Ranked, double CutScore)
{
    public IEnumerable<ImpactCandidate> Candidates => Ranked.Where(c => c.InBudget);

    /// <summary>0.89A [仮案-78]: 予算の境界より上にあるテストの関数（予算の席は使わない。変更を確かめる場所・直すかもしれないテスト）。順位の順。</summary>
    public IEnumerable<ImpactCandidate> Tests => Ranked.Where(c => c.IsTest && !c.InBudget && c.Score > 0 && c.Score >= CutScore);

    /// <summary>0.89A: 起点の語を名前か本文に持つのに、予算に入らなかった製品の関数。順位の順（順位は変えず、見落とさないように別に出す）。</summary>
    public IEnumerable<ImpactCandidate> StartsOutside => Ranked.Where(c => (c.NameHit || c.BodyHit) && !c.InBudget && !c.IsTest);
}

public static partial class ImpactEngine
{
    public const double HubInDegree = 12;
    public const int MaxDistance = 3;

    /// <summary>信号の名前と、人が読む呼び方。表示の順でもある。</summary>
    public static readonly IReadOnlyList<(string Key, string Label)> Signals =
    [
        ("name", "名前に起点の語"), ("body", "本文に起点の語"), ("graph", "呼び出しの距離"), ("tp", "起点と同じ型"), ("fl", "起点と同じファイル"),
        ("data", "共有するデータ"), ("types", "共有する型"), ("wire", "配線の規則（入口）"), ("cc", "過去に一緒に変わったファイル"), ("hub", "多くから呼ばれる（減点）"),
    ];

    /// <summary>なぜ候補になったか（解析が付ける理由。寄与の大きい信号の呼び名を並べる。screening[].why に残す）。</summary>
    public static string Why(ImpactCandidate c)
    {
        var parts = Signals.Where(s => s.Key != "hub" && c.Contributions.TryGetValue(s.Key, out var v) && v > 0)
            .OrderByDescending(s => c.Contributions[s.Key]).Take(3)
            .Select(s => s.Key == "graph" ? $"呼び出しの距離 {c.Dist}" : s.Label);
        var why = string.Join("・", parts);
        return why.Length == 0 ? "（寄与する信号なし）" : why;
    }

    /// <summary>予算 = 全体の 20% かつ 60 件以下（U-07-3 の目安。振り分けられる件数の上限）。</summary>
    public static int Budget(int total) => Math.Min((int)(total * 0.2), 60);

    [System.Text.RegularExpressions.GeneratedRegex(@"(^|[._-])(Unit|Integration|E2E)?Tests?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex TestName();

    /// <summary>
    /// テストのプロジェクト: 名前が Tests / Test で終わる、すべてのファイルが tests/ か test/ のフォルダの下、または関数の 3 割以上がテストの属性（fact・theory・testmethod・testcase）を持つ。
    /// 解析の結果だけで決める（ソースは読まない）。1 つのプロジェクトに製品とテストが混ざっているときは分けない。
    /// </summary>
    public static HashSet<string> TestProjects(IReadOnlyList<AnalysisSymbol> functions) =>
        functions.GroupBy(s => s.Project ?? "", StringComparer.Ordinal).Where(g => TestName().IsMatch(g.Key)
            || g.All(s => s.File.Split('/').SkipLast(1).Any(x => x.Equals("tests", StringComparison.OrdinalIgnoreCase) || x.Equals("test", StringComparison.OrdinalIgnoreCase)))
            || g.Count(s => s.Terms is { } t && t.Split(' ').Any(x => x is "fact" or "theory" or "testmethod" or "testcase")) * 10 >= g.Count() * 3)
            .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);

    /// <summary>型名.関数名（長い名前空間・引数を除く）。名前の一致を見るのに使う。</summary>
    public static string ShortName(string symbol)
    {
        var head = symbol.Split('(')[0];
        var parts = head.Split('.');
        return string.Join('.', parts.TakeLast(2));
    }

    /// <summary>名前と無関係で固定のハッシュ（FNV-1a）。同点の順位を崩す。</summary>
    public static uint TieHash(string s)
    {
        uint h = 2166136261;
        foreach (var b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 16777619; }
        return h;
    }

    /// <param name="cochange">起点のファイルと過去に一緒に変わったファイルの重み（root からの相対パス → 重み）。null なら信号なし。</param>
    /// <param name="withTests">テストの関数も予算の席に入れる（0.88A までの動き）。既定は、順位は付けるが席は使わせない。起点がテストの関数だけなら、いつも入れる。</param>
    /// <param name="useComments">キーワードをコメントにも探す（日本語の説明に依頼の言葉があるとき）。</param>
    public static ImpactResult Rank(AnalysisGraph g, ImpactStart start, ImpactWeights? weights = null,
        Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, double>>? cochange = null, bool useComments = false, bool withTests = false)
    {
        var w = weights ?? ImpactWeights.Default;
        // 対象 = 宣言のある関数（生成コード・擬似の記号は、呼び出しの経路には使うが候補にしない）
        var universe = g.Symbols.Where(s => s.Kind == "関数" && s.Synthetic is not true && s.Generated is not true).OrderBy(s => s.Symbol, StringComparer.Ordinal).ToList();
        var byId = universe.ToDictionary(s => s.Symbol, StringComparer.Ordinal);

        // ---- 起点 ----
        var nameHit = new HashSet<string>(StringComparer.Ordinal);
        var bodyHit = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in universe)
        {
            var sn = ShortName(s.Symbol);
            if (start.Functions.Any(f => s.Symbol.Contains(f, StringComparison.OrdinalIgnoreCase))) nameHit.Add(s.Symbol);
            if (start.Files.Any(f => s.File.Contains(f, StringComparison.OrdinalIgnoreCase))) nameHit.Add(s.Symbol);
            if (start.ExactSymbols.Contains(s.Symbol, StringComparer.Ordinal)) nameHit.Add(s.Symbol);
            foreach (var kw in start.Keywords)
            {
                if (sn.Contains(kw, StringComparison.OrdinalIgnoreCase)) nameHit.Add(s.Symbol);
                var k = kw.ToLowerInvariant();
                if ((s.Terms?.Contains(k, StringComparison.Ordinal) ?? false) || (useComments && (s.Comment?.Contains(k, StringComparison.Ordinal) ?? false))) bodyHit.Add(s.Symbol);
            }
        }
        var starts2 = new HashSet<string>(nameHit, StringComparer.Ordinal);
        starts2.UnionWith(bodyHit);

        // ---- 呼び出しの向きを両方にたどった距離（起点から最大 MaxDistance）----
        var adj = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var callers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Link(string a, string b) { if (!adj.TryGetValue(a, out var set)) adj[a] = set = new(StringComparer.Ordinal); set.Add(b); }
        foreach (var c in g.Calls)
        {
            if (!byId.ContainsKey(c.To)) continue;
            if (!callers.TryGetValue(c.To, out var cs)) callers[c.To] = cs = new(StringComparer.Ordinal);
            cs.Add(c.From);
            if (byId.ContainsKey(c.From)) { Link(c.From, c.To); Link(c.To, c.From); }
        }
        var dist = new Dictionary<string, int>(StringComparer.Ordinal);
        var frontier = new List<string>();
        foreach (var s in starts2.OrderBy(x => x, StringComparer.Ordinal)) { dist[s] = 0; frontier.Add(s); }
        for (var d = 1; d <= MaxDistance && frontier.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var m in frontier)
                if (adj.TryGetValue(m, out var ns))
                    foreach (var n in ns.OrderBy(x => x, StringComparer.Ordinal))
                        if (!dist.ContainsKey(n)) { dist[n] = d; next.Add(n); }
            frontier = next;
        }

        // ---- データ・型の共有（持つ関数が少ないほど強い）----
        var dataOf = g.Data.GroupBy(x => x.Symbol, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Select(y => y.Target).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var dfData = new Dictionary<string, int>(StringComparer.Ordinal);
        var dfType = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in universe)
        {
            if (dataOf.TryGetValue(s.Symbol, out var ds)) foreach (var x in ds) dfData[x] = dfData.GetValueOrDefault(x) + 1;
            if (s.Types is { } ts) foreach (var x in ts.Distinct()) dfType[x] = dfType.GetValueOrDefault(x) + 1;
        }
        var startSyms = starts2.Select(k => byId[k]).ToList();
        var s0Types = startSyms.Select(s => s.Container).Where(x => x is not null).ToHashSet();
        var s0Files = startSyms.Select(s => s.File).ToHashSet(StringComparer.Ordinal);
        var s0Data = startSyms.SelectMany(s => dataOf.TryGetValue(s.Symbol, out var ds) ? ds : []).ToHashSet(StringComparer.Ordinal);
        var s0TypeRefs = startSyms.SelectMany(s => s.Types ?? []).ToHashSet(StringComparer.Ordinal);
        var cc = cochange?.Invoke(s0Files) ?? new Dictionary<string, double>();

        // ---- 信号 → 寄与 → 順位 ----
        var rows = new List<(AnalysisSymbol S, Dictionary<string, double> C, double Score, int Dist, double Data, double Types, double Cc, bool Name, bool Body, bool Wire, bool Hub)>();
        foreach (var s in universe)
        {
            var isName = nameHit.Contains(s.Symbol); var isBody = starts2.Contains(s.Symbol);
            var dd = dist.TryGetValue(s.Symbol, out var dv) ? dv : -1;
            var dataS = dataOf.TryGetValue(s.Symbol, out var ds) ? ds.Where(s0Data.Contains).Sum(x => 2.0 / Math.Sqrt(dfData[x])) : 0;
            var typesS = (s.Types ?? []).Distinct().Where(s0TypeRefs.Contains).Sum(x => 1.0 / Math.Sqrt(dfType[x]));
            var hub = callers.TryGetValue(s.Symbol, out var cs) && cs.Count >= HubInDegree;
            var ccS = cc.GetValueOrDefault(s.File);
            var c = new Dictionary<string, double>();
            if (isName) c["name"] = w.Name; else if (isBody) c["body"] = w.Body;
            if (dd > 0) c["graph"] = w.Graph / dd;
            if (s.Container is not null && s0Types.Contains(s.Container)) c["tp"] = w.Tp;
            if (s0Files.Contains(s.File)) c["fl"] = w.Fl;
            if (dataS > 0) c["data"] = w.Data * Math.Min(6, dataS);
            if (typesS > 0) c["types"] = w.Types * Math.Min(3, typesS);
            if (hub) c["hub"] = -w.Hub;
            if (s.Wire is true) c["wire"] = w.Wire;
            if (ccS > 0) c["cc"] = w.Cc * ccS;
            rows.Add((s, c, c.Values.Sum(), dd, dataS, typesS, ccS, isName, isBody, s.Wire is true, hub));
        }
        var ranked = rows.OrderByDescending(r => r.Score).ThenBy(r => TieHash(r.S.Symbol)).ToList();
        var budget = Budget(universe.Count);
        // 0.89A [仮案-78]: テストの関数は予算の席を使わない
        var testProjects = TestProjects(universe);
        bool Test(AnalysisSymbol s) => testProjects.Contains(s.Project ?? "");
        var apart = !withTests && !startSyms.All(Test);
        int seats = 0; double cut = 0;
        var cands = new List<ImpactCandidate>(ranked.Count);
        foreach (var r in ranked)
        {
            var test = Test(r.S);
            var inb = seats < budget && !(apart && test);
            if (inb && ++seats == budget) cut = r.Score;
            cands.Add(new ImpactCandidate(r.S, cands.Count + 1, r.Score, r.C, r.Dist, r.Data, r.Types, r.Cc, r.Name, r.Body, r.Wire, r.Hub, inb, test));
        }
        return new ImpactResult(universe.Count, budget, nameHit.Count, starts2.Count, [.. s0Files.OrderBy(x => x, StringComparer.Ordinal)], cands, cut);
    }
}
