using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>台帳全体の点検（spec 04 §4.6）。見本の台帳 + 架空の Q&amp;A 表で、記録どうしの食い違い・放置・やり忘れと、ソースとの照合を確かめる。点検は何も書かない。</summary>
public class SweepTests
{
    static readonly DateOnly Today = new(2026, 11, 8);
    static LedgerSession Session(string d) => new(d, FixtureClock.Nov2026, userName: () => "tester");

    static string Imported()
    {
        var d = TmpCopy.Ledger("traceloop-sweep-");
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(Session(d), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        return d;
    }

    static List<SweepFinding> Run(string d, IReadOnlyDictionary<string, AnalysisView>? a = null) => LedgerSweep.Run(LedgerStore.Load(d), Today, 14, a);
    static List<SweepFinding> Of(List<SweepFinding> f, string code) => f.Where(x => x.Code == code).ToList();

    [Fact]
    public void Open_questions_under_a_settled_parent_long_open_and_unlinked_ones_are_found()
    {
        var d = Imported();
        var f = Run(d);
        Assert.Equal(["Q2611_002", "Q2611_024"], Of(f, "S_PARENT_DONE").Select(x => x.Subject).Order().ToArray());   // 親が決定・回答済みなのに子が未決
        Assert.Equal("Q2611_024", Assert.Single(Of(f, "S_LONG_OPEN")).Subject);                                       // 35 日
        Assert.Equal(5, Of(f, "S_UNLINKED").Count);
        Assert.All(f, x => Assert.DoesNotContain("中断理由", x.Message));                                            // 題名・本文を入れない
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Sweep_writes_nothing()
    {
        var d = Imported();
        string Digest() => string.Join("|", Directory.EnumerateFiles(d, "*.yml", SearchOption.AllDirectories).Order().Select(p => p + File.GetLastWriteTimeUtc(p).Ticks + new FileInfo(p).Length));
        var before = Digest();
        Run(d);
        Assert.Equal(before, Digest());
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Expired_deferral_children_all_settled_and_closed_change_request_with_open_question()
    {
        var d = Imported(); var s = Session(d);
        QaOps.Defer(s, "Q2611_006", "来月", "2026-11-01");                                       // 期限が過ぎている
        var f = Run(d);
        Assert.Equal("Q2611_006", Assert.Single(Of(f, "S_DEFER_EXPIRED")).Subject);
        QaOps.Defer(s, "Q2611_007", "来月", "2026-12-01");                                       // 期限はまだ
        Assert.Single(Of(Run(d), "S_DEFER_EXPIRED"));
        // 子がすべて解決した親
        QaOps.Proceed(s, "Q2611_002", null);
        var f2 = Run(d);
        Assert.DoesNotContain(f2, x => x.Code == "S_PARENT_DONE" && x.Subject == "Q2611_002");
        // 未決の協議が結び付いた変更要求を中止する
        QaOps.Link(s, "C2611_001", "Q2611_003");
        var snapC = LedgerStore.Load(d);   // 中止の操作はまだ無い（trace cr close は未実装）ので、読んだ台帳の写しを書き換えて点検する
        snapC.ChangeRequests["C2611_001"] = snapC.ChangeRequests["C2611_001"] with { Status = CrStatus.Cancelled };
        var f3 = LedgerSweep.Run(snapC, Today, 14, null);
        var closed = Assert.Single(Of(f3, "S_CR_CLOSED_OPEN_Q"), x => x.Related == "Q2611_003");
        Assert.Equal((Severity.Warning, "C2611_001"), (closed.Severity, closed.Subject));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void A_decision_with_no_reflecting_item_and_wait_state_mismatches_are_found()
    {
        var d = Imported(); var s = Session(d);
        QaOps.Decide(s, "Q2611_003", "A", null, null, null);
        QaOps.Link(s, "C2611_001", "Q2611_003");
        var nr = Assert.Single(Of(Run(d), "S_NO_REFLECT"));
        Assert.Equal(("Q2611_003", "C2611_001"), (nr.Subject, nr.Related));
        // 反映するアイテムができると消える
        var item = ItemOps.Add(s, "C2611_001", "しおりを自動で作る", ItemKind.Change);
        var path = Path.Combine(d, "changes", "C2611_001.yml");
        File.WriteAllText(path, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(path), $"(?m)^(\\s*)- id: \"{item.Id}\"\\r?\\n", m => m.Value + m.Groups[1].Value + "  decided_by: \"Q2611_003-A\"\n"));
        Assert.Empty(Of(Run(d), "S_NO_REFLECT"));
        // 協議待ちなのに待ち先が無い
        var snapW = LedgerStore.Load(d);   // 待ち先の無い「協議待ち」は、操作では作れないので、読んだ台帳の写しを書き換えて点検する
        var crW = snapW.ChangeRequests["C2611_001"];
        snapW.ChangeRequests["C2611_001"] = crW with { Items = [.. crW.Items.Select(i => i.Id == "C2611_001-02" ? i with { WaitingFor = [] } : i)] };
        var ws = Of(LedgerSweep.Run(snapW, Today, 14, null), "S_WAIT_STATE");
        Assert.Contains(ws, x => x.Subject == "C2611_001-02" && x.Severity == Severity.Warning);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Decision_and_alternative_outcomes_that_disagree_are_found()
    {
        var d = Imported();
        var path = Path.Combine(d, "discussions", "Q2611_001.yml");
        File.WriteAllText(path, File.ReadAllText(path).Replace("outcome: \"採用\"", "outcome: \"未決\"", StringComparison.Ordinal));
        var f = Of(Run(d), "S_ALT_OUTCOME");
        Assert.Equal("Q2611_001", Assert.Single(f).Subject);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Scope_symbols_missing_or_changed_and_stale_screening_are_found_against_the_analysis()
    {
        var d = Imported();
        var snap = LedgerStore.Load(d);
        var anchors = snap.Features.Values.SelectMany(f => f.Scope!.Entries.Select(e => e.Anchor).Concat(f.Scope.Include)).Where(a => a.Symbol is not null).ToList();
        var lastRun = snap.ChangeRequests["C2611_001"].AnalysisRuns[^1];
        // 台帳の記号とハッシュがそのまま解析に在る → 指摘なし
        AnalysisView View(string tree, Func<Anchor, string?> hash, bool present = true) => new(tree,
            anchors.Where(a => present && hash(a) is not null).DistinctBy(a => a.Symbol).ToDictionary(a => a.Symbol!, a => hash(a)!),
            new HashSet<string>(present ? anchors.Where(a => a.Hash is null).Select(a => a.Symbol!) : []));
        var same = new Dictionary<string, AnalysisView> { ["app"] = View(lastRun.Source.Tree, a => a.Hash ?? "v1:x") };
        var f0 = Run(d, same);
        Assert.DoesNotContain(f0, x => x.Code is "S_SCOPE_MISSING" or "S_SCOPE_CHANGED" or "S_RUN_STALE");
        // 本体が変わった
        var changed = new Dictionary<string, AnalysisView> { ["app"] = View(lastRun.Source.Tree, a => a.Hash is null ? "v1:x" : a.Hash + "-changed") };
        Assert.Contains(Run(d, changed), x => x.Code == "S_SCOPE_CHANGED");
        // 記号が無い・ソースの版が違う
        var gone = new Dictionary<string, AnalysisView> { ["app"] = View("v1:other", a => a.Hash, present: false) };
        var f2 = Run(d, gone);
        Assert.Contains(f2, x => x.Code == "S_SCOPE_MISSING");
        Assert.Equal("C2611_001", Assert.Single(Of(f2, "S_RUN_STALE")).Subject);
        // 解析が無ければ、ソースとの照合はしない
        Assert.DoesNotContain(Run(d), x => x.Code.StartsWith("S_SCOPE") || x.Code == "S_RUN_STALE");
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Every_finding_code_is_listed_and_loggable()
    {
        var kinds = LedgerSweep.Kinds.Select(k => k.Code).ToList();
        Assert.Equal(kinds.Count, kinds.Distinct().Count());
        Assert.All(kinds, k => Assert.Contains(k, TraceLoop.Core.Logging.LogRule.Allowed));
    }
}
