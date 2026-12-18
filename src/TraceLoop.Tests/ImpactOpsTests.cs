using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>洗い出しの実行の記録と振り分け（spec 03 §3.6.6）、候補の保持（§3.6.15）。</summary>
public class ImpactOpsTests
{
    static ImpactOps.RunRecord Rec(string kw = "memo") => new([new StartSpec(StartKind.Keyword, null, kw, null)],
        new SourceVersion("app", Vcs.Git, "abc1234", false, "v1:0f3a9c51d2e8"), new AnalyzerInfo("csharp-roslyn", "1.1.0", null), new RulesInfo("default/1", "v1:5a1c0e77b2d4"),
        new InputInfo(InputLevel.Good, 100, 0, []), new ResultInfo(40, 8, "v1:9be4417cd002"));

    static ImpactOps.ScreenRequest Rq(string sym, Decision d, string? reason = null) =>
        new(new Anchor { Root = "app", File = "src/A.cs", Kind = AnchorKind.Function, Symbol = sym, Hash = "v1:77d2e0a9c351" }, 1, "名前に起点の語", d, reason, null);

    static LedgerSession Session(string d) => new(d, userName: () => "tester");

    [Fact]
    public void A_run_gets_the_next_number_and_a_filed_change_request_moves_to_screening()
    {
        var d = TmpCopy.Ledger("traceloop-ops-");
        var s = Session(d);
        var cr = LedgerOps.RegisterChangeRequest(s, "検索を直す");
        Assert.Equal(1, ImpactOps.RecordRun(s, cr.Id, Rec()));
        Assert.Equal(2, ImpactOps.RecordRun(s, cr.Id, Rec("search")));
        var after = LedgerStore.Load(d).ChangeRequests[cr.Id];
        Assert.Equal(CrStatus.Screening, after.Status);
        Assert.Equal([1L, 2L], after.AnalysisRuns.Select(r => r.Run));
        Assert.Equal("memo", after.Starts[0].Keyword);                    // 起点は最初の実行のものを写す。2 回目の実行は run の中の写しに残る
        Assert.Equal(2, after.History.Count(h => h.Field == "status"));   // 起票と、洗い出し中への 1 回だけ
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Screening_numbers_items_after_the_existing_ones_and_requires_a_reason_for_exclusion()
    {
        var d = TmpCopy.Ledger("traceloop-ops-");
        var s = Session(d);
        var before = LedgerStore.Load(d).ChangeRequests["C2611_001"];
        var last = before.Items.Max(i => i.Id);
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Screen(s, "C2611_001", 1, [Rq("M:N.A.F", Decision.Excluded)]));        // 理由なしの対象外
        var oc = ImpactOps.Screen(s, "C2611_001", 1, [Rq("M:N.A.F", Decision.Target), Rq("M:N.A.G", Decision.Investigate)]);
        Assert.Equal("C2611_001-04", oc[0].ItemId);
        Assert.Null(oc[1].ItemId);
        var after = LedgerStore.Load(d).ChangeRequests["C2611_001"];
        Assert.Equal(before.Items.Count + 1, after.Items.Count);
        Assert.Equal(before.Screening.Count + 2, after.Screening.Count);
        Assert.Equal("C2611_001-03", last);
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Screen(s, "C2611_001", 9, [Rq("M:N.A.F", Decision.Target)]));         // 無い実行
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void A_numbered_candidate_cannot_be_changed_but_an_investigate_one_can_be_decided_again()
    {
        var d = TmpCopy.Ledger("traceloop-ops-");
        var s = Session(d);
        ImpactOps.Screen(s, "C2611_001", 1, [Rq("M:N.A.F", Decision.Target), Rq("M:N.A.G", Decision.Investigate)]);
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Screen(s, "C2611_001", 1, [Rq("M:N.A.F", Decision.Excluded, "やはり不要")]));
        var again = ImpactOps.Screen(s, "C2611_001", 1, [Rq("M:N.A.G", Decision.Excluded, "確認したが影響なし")]);
        Assert.True(again[0].Replaced);
        var cr = LedgerStore.Load(d).ChangeRequests["C2611_001"];
        Assert.Equal(1, cr.Screening.Count(x => x.Target.Anchor?.Symbol == "M:N.A.G"));   // 置き換わる（増えない）
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Candidates_keep_the_latest_three_runs_per_change_request_and_a_run_is_replaced_when_stored_again()
    {
        var d = TmpCopy.Ledger("traceloop-ops-");
        var index = new LedgerIndex(d);
        CandidateRow Row(string cr, long run, int rank) => new(cr, run, rank, "app", $"M:N.A.F{rank}", "src/A.cs", "v1:0f3a9c51d2e8", 10.0 - rank, 1, rank <= 2, "名前に起点の語", "{}");
        for (long run = 1; run <= 4; run++) index.StoreCandidates("C2611_001", run, [Row("C2611_001", run, 1), Row("C2611_001", run, 2)], DateTimeOffset.Now);
        index.StoreCandidates("C2611_002", 1, [Row("C2611_002", 1, 1)], DateTimeOffset.Now);
        Assert.Empty(index.LoadCandidates("C2611_001", 1));               // 最新の 3 実行（2〜4）だけ
        Assert.Equal(2, index.LoadCandidates("C2611_001", 2).Count);
        Assert.Equal(4, index.LatestCandidateRun("C2611_001"));
        Assert.Single(index.LoadCandidates("C2611_002", 1));              // 別の変更要求は触らない
        index.StoreCandidates("C2611_001", 4, [Row("C2611_001", 4, 1)], DateTimeOffset.Now);
        Assert.Single(index.LoadCandidates("C2611_001", 4));              // 同じ実行は置き換え
        Assert.Null(index.LatestCandidateRun("C2611_404"));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Params_and_digest_change_when_the_rules_or_the_order_change()
    {
        var a = ImpactOps.ParamsDigest("default/1", ("name", "10"), ("cc", "8"));
        Assert.Equal(a, ImpactOps.ParamsDigest("default/1", ("cc", "8"), ("name", "10")));    // 並びに依らない
        Assert.NotEqual(a, ImpactOps.ParamsDigest("default/1", ("name", "10"), ("cc", "9")));
        Assert.Matches("^v1:[0-9a-f]{12}$", a);
        Assert.NotEqual(ImpactOps.Digest(["a", "b"]), ImpactOps.Digest(["b", "a"]));
    }

    [Fact]
    public void A_run_with_given_starts_replaces_the_recorded_starts_and_says_so_in_the_history_only_when_they_change()
    {
        // 0.81A [仮案-67]
        var d = TmpCopy.Ledger("traceloop-ops-");
        var s = Session(d);
        var cr = LedgerOps.RegisterChangeRequest(s, "検索を直す").Id;
        ImpactOps.RecordRun(s, cr, Rec() with { ReplaceStarts = true });                  // 最初: 写すだけ（前が無いので履歴の行は無い）
        ImpactOps.RecordRun(s, cr, Rec() with { ReplaceStarts = true });                  // 同じ起点: 履歴の行は足さない
        Assert.DoesNotContain(LedgerStore.Load(d).ChangeRequests[cr].History, h => h.Field == "starts");
        ImpactOps.RecordRun(s, cr, Rec("search") with { ReplaceStarts = true });          // 違う起点: 置き換えと履歴
        var after = LedgerStore.Load(d).ChangeRequests[cr];
        Assert.Equal("search", after.Starts.Single().Keyword);
        var h = Assert.Single(after.History, x => x.Field == "starts");
        Assert.Equal("キーワード memo", h.From);
        Assert.Equal("キーワード search", h.To);
        ImpactOps.RecordRun(s, cr, Rec("again"));                                          // 記録した起点でのやり直し（置き換えない）
        Assert.Equal("search", LedgerStore.Load(d).ChangeRequests[cr].Starts.Single().Keyword);
        Assert.Throws<LedgerRequestException>(() => ImpactOps.RecordRun(s, cr, Rec() with { Starts = [], ReplaceStarts = true }));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Undo_returns_excluded_and_investigate_decisions_to_open_but_refuses_numbered_or_open_ones_as_a_whole()
    {
        // 0.81A: 取り消し（未決に戻す）
        var d = TmpCopy.Ledger("traceloop-ops-");
        var s = Session(d);
        var cr = LedgerOps.RegisterChangeRequest(s, "検索を直す").Id;
        ImpactOps.RecordRun(s, cr, Rec());
        ImpactOps.Screen(s, cr, 1, [Rq("M:A.T()", Decision.Target), Rq("M:A.X()", Decision.Excluded, "表示だけ"), Rq("M:A.Y()", Decision.Investigate)]);
        Anchor A(string sym) => Rq(sym, Decision.Target).Anchor;
        var before = File.ReadAllText(Path.Combine(d, "changes", cr + ".yml"));
        var numbered = Assert.Throws<LedgerRequestException>(() => ImpactOps.Unscreen(s, cr, 1, [A("M:A.X()"), A("M:A.T()")]));
        Assert.Contains($"{cr}-01", numbered.Message);
        var open = Assert.Throws<LedgerRequestException>(() => ImpactOps.Unscreen(s, cr, 1, [A("M:A.Y()"), A("M:A.Z()")]));
        Assert.Contains("未決", open.Message);
        Assert.Equal(before, File.ReadAllText(Path.Combine(d, "changes", cr + ".yml")));   // 全体を断る（1 件も戻さない）
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Unscreen(s, cr, 1, []));
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Unscreen(s, cr, 9, [A("M:A.X()")]));
        Assert.Equal(2, ImpactOps.Unscreen(s, cr, 1, [A("M:A.X()"), A("M:A.Y()"), A("M:A.X()")]));   // 重なりは 1 つに
        var after = LedgerStore.Load(d).ChangeRequests[cr];
        Assert.Equal(["M:A.T()"], after.Screening.Select(x => x.Target.Anchor!.Symbol!));
        var again = ImpactOps.Screen(s, cr, 1, [Rq("M:A.X()", Decision.Investigate)]);       // 戻したあとは新しい決定（決め直しではない）
        Assert.False(again[0].Replaced);
        CrOps.Cancel(s, cr, "やめた");
        Assert.Throws<LedgerRequestException>(() => ImpactOps.Unscreen(s, cr, 1, [A("M:A.X()")]));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }
}
