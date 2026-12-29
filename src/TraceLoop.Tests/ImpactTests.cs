using TraceLoop.Analyzers.CSharp;
using TraceLoop.Cli;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;

namespace TraceLoop.Tests;

/// <summary>洗い出し（spec 04 §4.3）。信号の足し算・予算・同点の崩し方・共変更の読み方。合格ライン（FocusCoach の 4 件）は scripts/impact-regression.py。</summary>
public class ImpactTests
{
    static AnalysisSymbol Fn(string name, string file = "a.cs", string? container = "T:A", string? terms = null, string[]? types = null, bool wire = false) =>
        new($"M:N.A.{name}", "関数", "p", file, container, "v1:" + new string('0', 12), null, null, null, Terms: terms ?? name.ToLowerInvariant(), Types: types, Wire: wire ? true : null);

    static AnalysisGraph G(IEnumerable<AnalysisSymbol> s, IEnumerable<(string From, string To)>? calls = null, IEnumerable<(string Sym, string Target)>? data = null) =>
        new([.. s], [], [.. (calls ?? []).Select(c => new AnalysisCall($"M:N.A.{c.From}", $"M:N.A.{c.To}", "確実", "direct", 1))], [.. (data ?? []).Select(d => new AnalysisData($"M:N.A.{d.Sym}", d.Target, "read", "確実", 1))], []);

    static ImpactStart Kw(params string[] k) => new(k, [], []);

    static ImpactCandidate Get(ImpactResult r, string name) => r.Ranked.First(c => c.Symbol.Symbol.EndsWith("." + name));

    [Fact]
    public void Score_is_the_sum_of_contributions_and_name_beats_body()
    {
        var g = G([Fn("Resume", terms: "resume"), Fn("Other", terms: "resume"), Fn("Unrelated", terms: "x")]);
        var r = ImpactEngine.Rank(g, Kw("resume"));
        var res = Get(r, "Resume"); var oth = Get(r, "Other");
        Assert.True(res.NameHit && !oth.NameHit && oth.BodyHit);
        Assert.Equal(10, res.Contributions["name"]);
        Assert.Equal(6, oth.Contributions["body"]);
        Assert.All(r.Ranked, c => Assert.Equal(c.Contributions.Values.Sum(), c.Score, 9));
    }

    [Fact]
    public void Distance_follows_calls_in_both_directions_up_to_three_and_nearer_scores_more()
    {
        var names = new[] { "Start", "B", "C", "D", "E" };
        var g = G(names.Select(n => Fn(n, file: n + ".cs", container: "T:" + n)), [("Start", "B"), ("C", "B"), ("D", "C"), ("E", "D")]);
        var r = ImpactEngine.Rank(g, new ImpactStart([], ["Start"], []));
        Assert.Equal([0, 1, 2, 3, -1], names.Select(n => Get(r, n).Dist));   // E は 4 つ先で圏外（距離の信号なし）
        Assert.True(Get(r, "B").Contributions["graph"] > Get(r, "C").Contributions["graph"]);
        Assert.DoesNotContain("graph", Get(r, "E").Contributions.Keys);
    }

    [Fact]
    public void A_function_called_from_many_places_is_penalised_as_a_hub()
    {
        var fns = Enumerable.Range(0, 14).Select(i => Fn("C" + i, file: $"c{i}.cs", container: "T:C" + i)).Append(Fn("Hub", file: "h.cs", container: "T:H")).ToList();
        var g = G(fns, Enumerable.Range(0, 14).Select(i => ("C" + i, "Hub")));
        var r = ImpactEngine.Rank(g, new ImpactStart([], ["C0"], []));
        var hub = Get(r, "Hub");
        Assert.True(hub.Hub);
        Assert.Equal(-3, hub.Contributions["hub"]);
    }

    [Fact]
    public void Shared_data_counts_more_when_fewer_functions_touch_it_and_wire_adds_a_fixed_weight()
    {
        var g = G([Fn("Start", file: "s.cs", container: "T:S"), Fn("Rare", file: "r.cs", container: "T:R"), Fn("Common", file: "c.cs", container: "T:C"), Fn("Entry", file: "e.cs", container: "T:E", wire: true), Fn("X1", file: "x1.cs", container: "T:X1"), Fn("X2", file: "x2.cs", container: "T:X2")],
            data: [("Start", "F:rare"), ("Rare", "F:rare"), ("Start", "F:common"), ("Common", "F:common"), ("X1", "F:common"), ("X2", "F:common")]);
        var r = ImpactEngine.Rank(g, new ImpactStart([], ["Start"], []));
        Assert.True(Get(r, "Rare").Contributions["data"] > Get(r, "Common").Contributions["data"]);
        Assert.Equal(6, Get(r, "Entry").Contributions["wire"]);
    }

    [Fact]
    public void Test_functions_keep_their_rank_but_do_not_use_the_budget()
    {
        // 製品 20（うち 3 つが語を持つ）＋テスト 20（全部が語を持ち、順位は上）。予算は 40 の 20% = 8
        var prod = Enumerable.Range(0, 20).Select(i => Fn("P" + i, file: $"src/p{i}.cs", container: "T:P" + i, terms: i < 3 ? "resume" : "x"));
        AnalysisSymbol T(int i, string project = "App.Tests", string file = "tests/t.cs", string terms = "fact resume") => Fn("ResumeT" + i, file: file, container: "T:T", terms: terms) with { Project = project };
        var g = G(prod.Concat(Enumerable.Range(0, 20).Select(i => T(i))).Append(Fn("FarTest", file: "tests/far.cs", container: "T:Far", terms: "fact x") with { Project = "App.Tests" }));
        var r = ImpactEngine.Rank(g, Kw("resume"));
        Assert.Equal(8, r.Candidates.Count());
        Assert.DoesNotContain(r.Candidates, c => c.IsTest);
        Assert.Equal(r.CutScore, r.Candidates.Last().Score);
        Assert.True(r.Ranked[0].IsTest);                                   // 順位そのものは変えない
        Assert.DoesNotContain(r.Tests, c => c.Symbol.Symbol.EndsWith(".FarTest"));   // 関係の薄いテストは出さない
        Assert.Equal(20, r.Tests.Count());                                 // 別の欄に出す
        var old = ImpactEngine.Rank(g, Kw("resume"), withTests: true);
        Assert.Equal(r.Ranked.Select(c => (c.Symbol.Symbol, c.Score)), old.Ranked.Select(c => (c.Symbol.Symbol, c.Score)));
        Assert.Equal(8, old.Candidates.Count(c => c.IsTest));
        // 起点がテストの関数だけ（テストを直す変更）なら、テストも席に入れる
        Assert.Contains(ImpactEngine.Rank(g, new ImpactStart([], ["ResumeT1"], [])).Candidates, c => c.IsTest);
    }

    [Fact]
    public void Tests_below_the_budget_border_are_not_listed()
    {
        // 14 関数の 20% = 3 席。語を名前に持つ製品 3 つで埋まり、境界の点は高い。配線だけの点のテストは境界より下
        var g = G(Enumerable.Range(0, 12).Select(i => Fn((i < 3 ? "Resume" : "P") + i, file: $"src/p{i}.cs", container: "T:P" + i, terms: "x"))
            .Append(Fn("ResumeWorks", file: "tests/a.cs", container: "T:A", terms: "fact") with { Project = "App.Tests" })
            .Append(Fn("Far", file: "tests/b.cs", container: "T:B", terms: "fact", wire: true) with { Project = "App.Tests" }));
        var r = ImpactEngine.Rank(g, Kw("resume"));
        Assert.True(Get(r, "Far").Score is > 0 && Get(r, "Far").Score < r.CutScore);
        Assert.Equal(["M:N.A.ResumeWorks"], r.Tests.Select(c => c.Symbol.Symbol));
    }

    [Theory]
    [InlineData("App.Tests", "x/t.cs", "x", true)]
    [InlineData("AppUnitTest", "x/t.cs", "x", false)]                       // 語の切れ目が無い名前は決めつけない
    [InlineData("App.Contest", "x/t.cs", "x", false)]
    [InlineData("App.IntegrationTests", "x/t.cs", "x", true)]
    [InlineData("Checks", "tests/Checks/t.cs", "x", true)]
    [InlineData("Checks", "src/latest/t.cs", "x", false)]
    [InlineData("Checks", "src/t.cs", "fact public void", true)]
    public void Test_projects_are_told_by_name_folder_or_attributes(string project, string file, string terms, bool expected) =>
        Assert.Equal(expected, ImpactEngine.TestProjects([Fn("A", file: file, terms: terms) with { Project = project }]).Count == 1);

    [Fact]
    public void Functions_that_handle_the_word_but_miss_the_budget_are_listed()
    {
        // 語を本文に持つ孤立した関数が、共変更の強いファイルに押し出される
        var fns = Enumerable.Range(0, 40).Select(i => Fn("Hot" + i, file: "hot.cs", container: "T:H", terms: "x")).Append(Fn("Reader", file: "r.cs", container: "T:R", terms: "itemname"))
            .Append(Fn("ReaderTest", file: "tests/r.cs", container: "T:RT", terms: "fact itemname") with { Project = "App.Tests" }).ToList();
        var r = ImpactEngine.Rank(G(fns), Kw("itemname"), cochange: _ => new Dictionary<string, double> { ["hot.cs"] = 2 });
        Assert.False(Get(r, "Reader").InBudget);
        Assert.Equal(["M:N.A.Reader"], r.StartsOutside.Select(c => c.Symbol.Symbol));
    }

    [Fact]
    public void Budget_is_twenty_percent_capped_at_sixty_and_ties_break_by_a_name_independent_hash()
    {
        Assert.Equal(3, ImpactEngine.Budget(15));
        Assert.Equal(60, ImpactEngine.Budget(1000));
        var g = G(Enumerable.Range(0, 40).Select(i => Fn("F" + i, file: $"f{i}.cs", container: "T:F" + i)));
        var a = ImpactEngine.Rank(g, Kw("nomatch"));
        var b = ImpactEngine.Rank(G(g.Symbols.Reverse()), Kw("nomatch"));
        Assert.Equal(0, a.AllStarts);
        Assert.Equal(a.Ranked.Select(c => c.Symbol.Symbol), b.Ranked.Select(c => c.Symbol.Symbol));   // 入力の並びに依らず同じ順
        Assert.Equal(8, a.Budget);
        Assert.Equal(8, a.Candidates.Count());
    }

    [Fact]
    public void Generated_symbols_are_not_candidates_but_still_carry_calls()
    {
        var gen = Fn("Main") with { Generated = true };
        var g = new AnalysisGraph([Fn("A"), gen], [], [new AnalysisCall(gen.Symbol, "M:N.A.A", "確実", "direct", 1)], [], []);
        var r = ImpactEngine.Rank(g, new ImpactStart([], ["A"], []));
        Assert.Equal(1, r.Total);
    }

    [Fact]
    public void Cochange_weights_files_by_one_over_the_commit_size_and_skips_huge_commits_and_foreign_paths()
    {
        var lines = new List<string> { "@c1", "root/src/a.cs", "root/src/b.cs", "", "@c2", "root/src/a.cs", "root/src/b.cs", "root/src/c.cs", "root/readme.md", "outside/z.cs", "", "@c3" };
        lines.AddRange(Enumerable.Range(0, 31).Select(i => $"root/src/big{i}.cs"));
        lines.Add("root/src/a.cs");
        var cc = GitCochange.FromLog(string.Join("\n", lines), ["src/a.cs"], "root/", f => f.EndsWith(".cs"));
        Assert.Equal(1.0 / 2 + 1.0 / 3, cc["src/b.cs"], 9);
        Assert.Equal(1.0 / 3, cc["src/c.cs"], 9);
        Assert.DoesNotContain("src/a.cs", cc.Keys);                       // 起点自身は除く
        Assert.DoesNotContain(cc.Keys, k => k.StartsWith("src/big"));     // 31 ファイルのコミットは除く
        Assert.DoesNotContain("readme.md", cc.Keys);                      // ソースでないものは除く
    }

    [Fact]
    public void Sample_project_ranks_the_matching_class_in_the_budget()
    {
        var r = CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1"), []);
        var res = ImpactEngine.Rank(new AnalysisGraph(r.Symbols, r.Entries, r.Calls, r.Data, r.Branches), Kw("memo"));
        Assert.Equal(15, res.Total);
        Assert.Equal(3, res.Budget);
        Assert.Contains(res.Candidates, c => c.Symbol.Symbol.Contains("MemoService.Search"));
        Assert.All(res.Candidates, c => Assert.True(c.Score >= res.CutScore));
    }
}

public class ImpactCliTests
{
    static async Task<(int Code, string Out, string Err)> Run(string cwd, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await TraceApp.RunAsync(args, o, e, k => k == "TRACELOOP_LOG" ? "off" : null, cwd);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Impact_needs_an_analysis_and_a_start_then_lists_candidates_from_the_index()
    {
        var d = TmpCopy.Ledger("traceloop-imp-");
        var src = Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1");
        File.WriteAllText(Path.Combine(d, "local.yml"), $"roots:\n  app: \"{src.Replace("\\", "\\\\")}\"\n");
        var none = await Run(d, "impact", "-k", "memo", "--ledger", d);
        Assert.Equal(1, none.Code);
        Assert.Contains("解析結果がありません", none.Err);
        await Run(d, "scan", "--reverse", "--ledger", d);
        var nostart = await Run(d, "impact", "--ledger", d);
        Assert.Equal(2, nostart.Code);
        var nomatch = await Run(d, "impact", "-k", "zzzqqq", "--ledger", d);
        Assert.Equal(1, nomatch.Code);
        var ok = await Run(d, "impact", "-k", "memo", "--no-cochange", "--top", "5", "--ledger", d);
        Assert.Equal(0, ok.Code);
        Assert.Contains("予算 3 件", ok.Out);
        Assert.Contains("表示 5 件", ok.Out);
        Assert.Contains("圏外", ok.Out);                                  // --top が予算より大きいと、圏外の上位も見える
        var json = await Run(d, "impact", "-k", "memo", "--no-cochange", "--json", "--ledger", d);
        using var doc = System.Text.Json.JsonDocument.Parse(json.Out);
        Assert.Equal(3, doc.RootElement.GetProperty("candidates").GetArrayLength());
        TmpCopy.Rm(d);
    }
}

public class StartAdvisorTests
{
    static AnalysisGraph Graph(params (string Name, string Terms)[] fns) =>
        new([.. fns.Select(f => new AnalysisSymbol($"M:N.A.{f.Name}", "関数", "p", "a.cs", "T:A", "v1:000000000000", null, null, null, Terms: f.Terms))], [], [], [], []);

    [Fact]
    public void Hits_count_name_and_body_matches_separately_and_give_samples()
    {
        var g = Graph(("Resume", "x"), ("Other", "resume card"), ("Plain", "y"));
        var h = StartAdvisor.Hits(g, "resume");
        Assert.Equal((1, 1, 2), (h.NameHits, h.BodyHits, h.Total));
        Assert.Equal(2, h.Samples.Count);
    }

    [Fact]
    public void Proposal_keeps_words_with_one_to_twenty_five_hits_fewest_first_and_explains_the_rest()
    {
        var fns = Enumerable.Range(0, 30).Select(i => ($"Common{i}", "common")).Append(("Rare", "rare")).Append(("Mid", "mid")).Append(("Mid2", "mid")).ToArray();
        var (proposed, cands, nomatch, broad) = StartAdvisor.Propose(Graph(fns), "common rare mid absent the");
        Assert.Equal(["rare", "mid"], proposed.Select(p => p.Word));   // 1 件・2 件の順。common は 30 件で広すぎる
        Assert.Equal((4, 1, 1), (cands, nomatch, broad));              // the は除く語
    }

    /// <summary>0.91B: 候補はテストのプロジェクトの型で埋めない。テストにしか合わない語では、テストの型を挙げる。</summary>
    [Fact]
    public void Type_names_of_test_projects_are_not_proposed_unless_only_tests_match()
    {
        static AnalysisSymbol F(string project, string type, string name, string terms) => new($"M:N.{type}.{name}", "関数", project, "a.cs", "T:" + type, "v1:000000000000", null, null, null, Terms: terms);
        var g = new AnalysisGraph([
            .. Enumerable.Range(0, 5).SelectMany(t => Enumerable.Range(0, 6 + t).Select(i => F("App.Tests", $"Get{(char)('A' + t)}Tests", "T" + i, "fixture"))),   // 製品より関数の多いテストの型 5 つ
            .. Enumerable.Range(0, 3).Select(i => F("App", "Store", "Read" + i, "get")),
            F("App", "GetView", "Show", "x")], [], [], [], []);
        var get = StartAdvisor.Hits(g, "get");
        Assert.True(get.Total > StartAdvisor.TooBroad);
        Assert.Equal([("GetView", 1), ("Store", 3)], StartAdvisor.Narrower(g, get).Select(h => (h.Word, h.Total)));
        Assert.Equal(["GetETests", "GetDTests", "GetCTests", "GetBTests"], StartAdvisor.Narrower(g, StartAdvisor.Hits(g, "fixture")).Select(h => h.Word));
    }

    /// <summary>0.91A [仮案-81]: 広すぎる語には、その語に合う型の名前で 25 件以下に収まるものを挙げる。</summary>
    [Fact]
    public void A_too_broad_word_gets_type_names_that_are_narrow_enough()
    {
        static AnalysisSymbol F(string type, string name, string terms) => new($"M:N.{type}.{name}", "関数", "p", "a.cs", "T:" + type, "v1:000000000000", null, null, null, Terms: terms);
        var g = new AnalysisGraph([
            .. Enumerable.Range(0, 30).Select(i => F("CheckAll", "M" + i, "x")),        // 語を名前に含むが、それ自体が広すぎる
            .. Enumerable.Range(0, 3).Select(i => F("CheckRule", "R" + i, "x")),
            .. Enumerable.Range(0, 5).Select(i => F("Runner", "S" + i, "check")),       // 本文で合う
            F("CheckOne", "Only", "x"), F("Other", "Z", "nothing")], [], [], [], []);
        var hit = StartAdvisor.Hits(g, "check");
        Assert.True(hit.Total > StartAdvisor.TooBroad);
        Assert.Equal([("CheckRule", 3), ("CheckOne", 1), ("Runner", 5)], StartAdvisor.Narrower(g, hit).Select(h => (h.Word, h.Total)));
        Assert.Empty(StartAdvisor.Narrower(g, StartAdvisor.Hits(g, "rule")));            // 広すぎない語には出さない（CheckRule に合うが 3 件）
    }
}

public class ImpactAdvisorCliTests
{
    [Fact]
    public async Task Suggest_prints_words_without_ranking_and_per_word_hit_counts_are_shown()
    {
        var d = TmpCopy.Ledger("traceloop-adv-");
        var src = Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1");
        File.WriteAllText(Path.Combine(d, "local.yml"), $"roots:\n  app: \"{src.Replace("\\", "\\\\")}\"\n");
        async Task<(int, string, string)> Run(params string[] a)
        {
            var o = new StringWriter(); var e = new StringWriter();
            var code = await TraceApp.RunAsync(a, o, e, k => k == "TRACELOOP_LOG" ? "off" : null, d);
            return (code, o.ToString(), e.ToString());
        }
        await Run("scan", "--reverse", "--ledger", d);
        var (c1, o1, _) = await Run("impact", "--suggest", "Search the memo list and archive old ones", "--ledger", d);
        Assert.Equal(0, c1);
        Assert.Contains("起点の提案", o1);
        Assert.Contains("起点には自動で入りません", o1);
        Assert.DoesNotContain("予算", o1);                                  // 順位づけはしない
        var (c2, o2, _) = await Run("impact", "-k", "e", "--no-cochange", "--ledger", d);   // 語ごとの合う関数の件数を出す
        Assert.Equal(0, c2);
        Assert.Contains("語ごとの合う関数: e 15", o2);
        TmpCopy.Rm(d);
    }
}
