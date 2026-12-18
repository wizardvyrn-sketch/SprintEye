using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>機能候補のまとめ方（spec 04 §4.2 手順 3、[仮案-37]）と、機能の確定・改名（手順 4）。</summary>
public class FeatureTests
{
    static AnalysisSymbol Fn(string type, string name, string file = "a.cs") =>
        new($"M:N.{type}.{name}", "関数", "p", file, $"T:N.{type}", "v1:" + new string('0', 12), null, null, null, Terms: name.ToLowerInvariant());

    static AnalysisCall Call(string from, string to) => new($"M:N.{from}", $"M:N.{to}", "確実", "direct", 1);

    static AnalysisGraph G(IEnumerable<AnalysisSymbol> s, IEnumerable<AnalysisCall>? calls = null, IEnumerable<AnalysisEntry>? entries = null) =>
        new([.. s], [.. entries ?? []], [.. calls ?? []], [], []);

    [Fact]
    public void Small_types_are_one_candidate_each_and_entries_are_listed()
    {
        var g = G([Fn("A", "Run"), Fn("A", "Step"), Fn("B", "Save")], entries: [new AnalysisEntry("M:N.A.Run", "main", "確実", null)]);
        var c = FeatureCandidates.Propose(g);
        Assert.Equal(["T:N.A", "T:N.B"], c.Select(x => x.Key).Order());
        var a = c.First(x => x.Key == "T:N.A");
        Assert.False(a.Split);
        Assert.Single(a.Entries);
        Assert.Equal(EntryKind.Main, a.Entries[0].Kind);
        Assert.Equal("A", a.SuggestedName);
    }

    [Fact]
    public void A_big_type_is_split_by_the_entry_that_reaches_it_with_leftovers_and_tiny_branches_folded()
    {
        var fns = Enumerable.Range(0, 30).Select(i => Fn("Big", "F" + i)).ToList();
        // F0（入口）→ F1 → F2 → F3 → F4（距離 4 は届かない）。F5（入口）→ F6 だけ（枝が小さいので「その他」へ）
        var calls = new[] { Call("Big.F0", "Big.F1"), Call("Big.F1", "Big.F2"), Call("Big.F2", "Big.F3"), Call("Big.F3", "Big.F4"), Call("Big.F5", "Big.F6") };
        var entries = new[] { new AnalysisEntry("M:N.Big.F0", "XAMLイベント", "確実", null), new AnalysisEntry("M:N.Big.F5", "XAMLイベント", "確実", null) };
        var c = FeatureCandidates.Propose(G(fns, calls, entries));
        var byKey = c.ToDictionary(x => x.Key);
        Assert.Equal(4, byKey["T:N.Big#M:N.Big.F0"].Members.Count);                   // F0〜F3（距離 3 まで）
        Assert.True(byKey["T:N.Big#M:N.Big.F0"].Split);
        Assert.DoesNotContain("T:N.Big#M:N.Big.F5", byKey.Keys);                       // 2 関数の枝は「その他」へ
        Assert.Equal(30 - 4, byKey["T:N.Big#rest"].Members.Count);
        Assert.Equal("Big: F0", byKey["T:N.Big#M:N.Big.F0"].SuggestedName);
        Assert.Equal(30, c.Sum(x => x.Members.Count));                                 // 関数はちょうど 1 つの候補に入る
    }

    [Fact]
    public void A_shared_function_in_a_big_type_goes_to_common_not_to_an_entry_branch()
    {
        var fns = Enumerable.Range(0, 28).Select(i => Fn("Big", "F" + i)).Concat(Enumerable.Range(0, 12).Select(i => Fn("U" + i, "Use"))).ToList();
        var calls = Enumerable.Range(0, 12).Select(i => Call($"U{i}.Use", "Big.F27")).Append(Call("Big.F0", "Big.F27")).ToList();
        var c = FeatureCandidates.Propose(G(fns, calls, [new AnalysisEntry("M:N.Big.F0", "main", "確実", null)]));
        Assert.Contains(c, x => x.Key == "T:N.Big#common" && x.Members.Any(m => m.Symbol.EndsWith("F27")));
    }

    [Fact]
    public void Resolve_unions_entries_and_included_types_minus_excluded()
    {
        var g = G([Fn("A", "X"), Fn("A", "Y"), Fn("B", "Z", "b.cs")]);
        Anchor Typ(string t) => new() { Root = "app", File = "a.cs", Kind = AnchorKind.Type, Symbol = "T:N." + t };
        var f = new Feature
        {
            Id = "F2611_001", Name = "n", Status = RecordStatus.Active,
            Scope = new Scope([new ScopeEntry(new Anchor { Root = "app", File = "b.cs", Kind = AnchorKind.Function, Symbol = "M:N.B.Z" }, EntryKind.Main, Certainty.Certain)],
                [Typ("A")], [new Anchor { Root = "app", File = "a.cs", Kind = AnchorKind.Function, Symbol = "M:N.A.Y" }]),
        };
        Assert.Equal(["M:N.A.X", "M:N.B.Z"], FeatureCandidates.Resolve(f, g));
    }

    [Fact]
    public void Resolve_takes_every_function_under_a_folder_anchor()
    {
        // 取り込みの files は末尾「/」がフォルダ全体（種類は「その他」、spec 04 §4.7）。0.72B までは 1 件も当たらず、地図で「実装: 抜け」になった
        var g = G([Fn("A", "X", "src/Core/a.cs"), Fn("B", "Y", "src/Core/Judging/b.cs"), Fn("C", "Z", "src/Core/Records/c.cs"), Fn("D", "W", "src/CoreX/d.cs")]);
        static Anchor Folder(string dir) => new() { Root = "app", File = dir, Kind = AnchorKind.Other };
        static Anchor OneFile(string file) => new() { Root = "app", File = file, Kind = AnchorKind.File };
        Feature F(Anchor[] include, params Anchor[] exclude) => new() { Id = "F2611_001", Name = "n", Status = RecordStatus.Active, Scope = new Scope([], include, exclude) };

        Assert.Equal(["M:N.A.X", "M:N.B.Y", "M:N.C.Z"], FeatureCandidates.Resolve(F([Folder("src/Core/")]), g));                     // 下の階層も。名前が似た src/CoreX/ は入らない
        Assert.Equal(["M:N.A.X"], FeatureCandidates.Resolve(F([Folder("src/Core/")], Folder("src/Core/Judging/"), OneFile("src/Core/Records/c.cs")), g));   // 除くのもフォルダ・ファイル
        Assert.Empty(FeatureCandidates.Resolve(F([Folder("src/Nothing/")]), g));                                                      // 無いフォルダは 0 件（地図では「抜け」のまま）
        Assert.Empty(FeatureCandidates.Resolve(F([Folder("src/Core")]), g));                                                          // 末尾に「/」の無い「その他」はフォルダではない
    }

    static LedgerSession Session(string d) => new(d, FixtureClock.Nov2026, userName: () => "tester");

    static FeatureOps.Draft Draft(string key) => new(key, [], [new Anchor { Root = "app", File = "a.cs", Kind = AnchorKind.Type, Symbol = key }]);

    [Fact]
    public void Accept_numbers_the_feature_merges_candidates_and_refuses_an_already_accepted_candidate()
    {
        var d = TmpCopy.Ledger("traceloop-feat-");
        var s = Session(d);
        var f = FeatureOps.Accept(s, "メモの管理", null, [Draft("T:N.A"), Draft("T:N.B")]);
        Assert.Equal("F2611_003", f.Id);
        var back = LedgerStore.Load(d).Features["F2611_003"];
        Assert.Equal("T:N.A | T:N.B", back.Origin!.Note);
        Assert.Equal(OriginKind.Reverse, back.Origin.Kind);
        Assert.Equal(2, back.Scope!.Include.Count);
        Assert.Equal("F2611_003", FeatureOps.AcceptedKeys(LedgerStore.Load(d))["T:N.B"]);
        Assert.Throws<LedgerRequestException>(() => FeatureOps.Accept(s, "別名", null, [Draft("T:N.B")]));
        Assert.Throws<LedgerRequestException>(() => FeatureOps.Accept(s, "  ", null, [Draft("T:N.C")]));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Rename_changes_the_name_and_records_the_change_in_the_history()
    {
        var d = TmpCopy.Ledger("traceloop-feat-");
        var s = Session(d);
        var f = FeatureOps.Rename(s, "F2611_001", "再開カード");
        Assert.Equal("再開カード", f.Name);
        var h = LedgerStore.Load(d).Features["F2611_001"].History.Last();
        Assert.Equal(("name", "再開カードの表示", "再開カード"), (h.Field, h.From, h.To));
        Assert.Throws<LedgerRequestException>(() => FeatureOps.Rename(s, "F2611_001", "再開カード"));   // 同じ名前
        Assert.Throws<LedgerRequestException>(() => FeatureOps.Rename(s, "F2611_404", "x"));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }
}
