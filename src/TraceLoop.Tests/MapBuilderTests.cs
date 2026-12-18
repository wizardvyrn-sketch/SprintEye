using TraceLoop.Analyzers.CSharp;
using TraceLoop.Bridge;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Import;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>システムマップの導出（spec 05 §5.5）。見本の台帳 + 解析結果 + 確定した機能 + 振り分けたアイテム + 取り込んだ協議から、地図 1 枚分を作る。</summary>
public class MapBuilderTests
{
    static (string Dir, MapResult Map, AnalysisGraph Graph) Setup(bool accept = true, bool qa = true)
    {
        var d = TmpCopy.Ledger("traceloop-map-");
        var r = CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1"), []);
        var index = new LedgerIndex(d);
        index.StoreAnalysis(r, DateTimeOffset.Now, 1);
        var graph = index.LoadGraph("app")!;
        var s = new LedgerSession(d, userName: () => "tester");
        if (accept)
        {
            var cands = FeatureCandidates.Propose(graph);
            FeatureOps.Accept(s, "メモの管理", null, [FeatureOps.DraftOf(cands.First(c => c.Type.EndsWith("MemoService")), "app")]);
            FeatureOps.Accept(s, "起動", null, [FeatureOps.DraftOf(cands.First(c => c.Type.EndsWith("Program")), "app")]);
            // 振り分け: MemoService の関数を対象にする → その機能に属するアイテムになる
            var fn = graph.Symbols.First(x => x.Symbol.Contains("MemoService.Search"));
            ImpactOps.Screen(s, "C2611_001", 1, [new ImpactOps.ScreenRequest(new Anchor { Root = "app", File = fn.File, Kind = AnchorKind.Function, Symbol = fn.Symbol, Hash = fn.Hash }, 0, "名前に起点の語", Decision.Target, null, "検索の条件を直す")]);
        }
        if (qa)
        {
            var q = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
            QaOps.Import(s, QaProfile.Parse("fc", File.ReadAllText(Path.Combine(q, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(q, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        }
        return (d, MapBuilder.Build(d, null), graph);
    }

    [Fact]
    public void Features_get_function_counts_from_their_scope_and_items_attach_by_anchor()
    {
        var (d, m, _) = Setup();
        Assert.True(m.HasAnalysis);
        Assert.Equal("良好", m.Level);
        var memo = m.Features.First(f => f.Name == "メモの管理");
        Assert.Equal(8, memo.Functions);                                    // MemoService の関数 8
        Assert.Equal(1, m.Features.First(f => f.Name == "起動").Entries);    // Main が入口
        var item = m.Items.First(i => i.Summary == "検索の条件を直す");
        Assert.Equal(memo.Id, item.Feature);
        Assert.Equal(1, memo.Items);
        Assert.Equal(1, memo.OpenItems);                                    // 未着手
        Assert.Equal(2, m.Features.Count(f => f.Functions == 0));          // サンプル台帳の 2 件は範囲が解析結果に無い
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Data_nodes_and_edges_come_from_the_analysis_with_access_and_primary_data()
    {
        var (d, m, _) = Setup(qa: false);
        var memo = m.Features.First(f => f.Name == "メモの管理");
        var edges = m.Edges.Where(e => e.Feature == memo.Id).ToList();
        Assert.NotEmpty(edges);
        Assert.All(edges, e => Assert.Contains(m.Data, x => x.Id == e.Data));
        Assert.Contains(edges, e => e.Access is "write" or "both");
        Assert.NotNull(memo.PrimaryData);
        Assert.All(m.Data, x => Assert.Equal("共有変数", x.Kind));
        Assert.True(m.DataTotal >= m.Data.Count);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Ring_marks_unimplemented_sections_as_unlinked_and_the_talk_section_follows_the_discussions()
    {
        var (d, m, _) = Setup(qa: false);
        var f = m.Features.First(x => x.Name == "メモの管理");
        string State(string key) => f.Ring.Single(r => r.Key == key).State;
        Assert.Equal("ok", State("impl"));
        Assert.Equal(["unlinked", "unlinked", "unlinked"], new[] { State("tests"), State("results"), State("talk") });   // 検査事項・テスト結果・協議はまだ元が無い
        Assert.Equal("unlinked", State("human"));
        Assert.Equal("要確認", f.Health);                                                                              // 未了のアイテムがある
        Assert.Equal("良好", m.Features.First(x => x.Name == "起動").Health);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Talks_attach_to_features_by_refs_and_by_the_items_they_block_and_open_talks_make_the_feature_need_action()
    {
        var (d, m, _) = Setup(qa: true);
        Assert.Equal(53, m.Talks.Count);
        var s = new LedgerSession(d, userName: () => "tester");
        var memo = m.Features.First(f => f.Name == "メモの管理");
        var item = m.Items.First(i => i.Feature == memo.Id);
        var open = m.Talks.First(t => t.Status == "未回答" && t.Id != "Q2611_002").Id;
        QaOps.Wait(s, item.Id, open);                                       // 未回答の協議がこの機能のアイテムを止める
        var m2 = MapBuilder.Build(d, null);
        Assert.Contains(memo.Id, m2.Talks.First(t => t.Id == open).Features);
        var f2 = m2.Features.First(f => f.Id == memo.Id);
        Assert.Equal("gap", f2.Ring.Single(r => r.Key == "talk").State);
        Assert.Equal("要対応", f2.Health);
        Assert.True(f2.OpenTalks >= 1);   // 取り込んだ表の関連 ID が、確定した機能を指す協議も含む
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Without_an_analysis_the_map_still_shows_features_items_and_talks()
    {
        var d = TmpCopy.Ledger("traceloop-map-");
        var m = MapBuilder.Build(d, null);
        Assert.False(m.HasAnalysis);
        Assert.Equal(2, m.Features.Count);
        Assert.Empty(m.Edges);
        Assert.Equal(3, m.Items.Count);
        Assert.Single(m.Crs);
        Assert.True(m.Crs[0].Done < m.Crs[0].Total);   // 見本の変更要求は未了あり
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Layers_follow_calls_between_features_and_data_names_are_short()
    {
        var (d, m, _) = Setup(qa: false);
        Assert.Equal(0, m.Features.First(f => f.Name == "起動").Layer);              // Program は誰からも呼ばれない
        Assert.True(m.Features.First(f => f.Name == "メモの管理").Layer >= 1);       // Program から呼ばれる
        Assert.Equal("MemoService._memos", MapBuilder.DataName("F:MiniApp.Core.MemoService._memos"));
        TmpCopy.Rm(d);
    }
}
