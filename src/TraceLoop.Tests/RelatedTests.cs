using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>協議どうしの関連と波及先の確認（spec 04 §4.6 段階 B）。関連の記録・付随解決・重複・新しい協議・波及先の計算・点検の指摘。</summary>
public class RelatedTests
{
    static readonly DateOnly Today = new(2026, 11, 8);
    static LedgerSession Session(string d) => new(d, FixtureClock.Nov2026, userName: () => "tester");

    static string Imported()
    {
        var d = TmpCopy.Ledger("traceloop-rel-");
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(Session(d), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        return d;
    }

    [Fact]
    public void Relate_records_the_verdict_overwrites_the_same_target_and_survives_a_reload_and_a_reimport()
    {
        var d = Imported(); var s = Session(d);
        Assert.Throws<LedgerRequestException>(() => QaOps.Relate(s, "Q2611_002", "Q2611_001", RelatedKind.ResolvedBy, null));   // 付随解決は resolve-by
        Assert.Throws<LedgerRequestException>(() => QaOps.Relate(s, "Q2611_002", "Q2611_002", RelatedKind.Related, null));      // 自分自身
        Assert.Throws<LedgerRequestException>(() => QaOps.Relate(s, "Q2611_002", "Q9999_001", RelatedKind.Related, null));      // 台帳に無い
        QaOps.Relate(s, "Q2611_002", "Q2611_001", RelatedKind.Related, "前提になる");
        var q = QaOps.Relate(s, "Q2611_002", "Q2611_001", RelatedKind.NotRelated, null);            // 同じ相手は上書き
        var r = Assert.Single(q.Related);
        Assert.Equal(("Q2611_001", RelatedKind.NotRelated, "tester"), (r.To, r.Kind, r.By));
        Assert.Equal(["関連", "関係なし"], LedgerStore.Load(d).Discussions["Q2611_002"].History.Where(h => h.Field == "related").Select(h => h.To!).ToArray());
        Assert.Equal(RelatedKind.NotRelated, Assert.Single(LedgerStore.Load(d).Discussions["Q2611_002"].Related).Kind);   // 読み直しても残る
        QaOps.Relate(s, "Q2611_002", "F2611_001", RelatedKind.Related, null);                                              // 機能も相手にできる
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(s, QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        Assert.Equal(2, LedgerStore.Load(d).Discussions["Q2611_002"].Related.Count);                                       // 再取り込みで消えない
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Validator_rejects_related_to_self_unknown_ids_and_duplicates()
    {
        var d = Imported();
        var snap = LedgerStore.Load(d);
        var q = snap.Discussions["Q2611_002"];
        snap.Discussions["Q2611_002"] = q with { Related = [new("Q2611_002", RelatedKind.Related, "u", "2026-11-08T10:00:00+09:00", null), new("Q9999_001", RelatedKind.Related, "u", "2026-11-08T10:00:00+09:00", null), new("Q2611_001", RelatedKind.Related, "u", "2026-11-08T10:00:00+09:00", null), new("Q2611_001", RelatedKind.NotRelated, "u", "2026-11-08T10:00:00+09:00", null)] };
        var diags = LedgerValidator.Check(snap).Where(x => x.Severity == Severity.Error).ToList();
        Assert.Contains(diags, x => x.Code == "E_RULE" && x.Message.Contains("自分自身"));
        Assert.Contains(diags, x => x.Code == "E_REF" && x.Message.Contains("Q9999_001"));
        Assert.Contains(diags, x => x.Code == "E_RULE" && x.Message.Contains("重複"));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void ResolveBy_makes_the_question_answered_or_withdrawn_and_records_the_relation_in_one_operation()
    {
        var d = Imported(); var s = Session(d);
        Assert.Throws<LedgerRequestException>(() => QaOps.ResolveBy(s, "Q2611_002", "Q2611_003", RelatedKind.ResolvedBy, null));   // 根拠が未決
        Assert.Throws<LedgerRequestException>(() => QaOps.ResolveBy(s, "Q2611_002", "Q2611_001", RelatedKind.Related, null));       // 種類が違う
        var q = QaOps.ResolveBy(s, "Q2611_002", "Q2611_001", RelatedKind.ResolvedBy, "親の結論で足りる");
        Assert.Equal((QStatus.Answered, RelatedKind.ResolvedBy), (q.Status, Assert.Single(q.Related).Kind));
        var h = LedgerStore.Load(d).Discussions["Q2611_002"].History;
        Assert.Contains(h, x => x.Field == "status" && x.Reason == "付随解決: Q2611_001（親の結論で足りる）");
        Assert.Throws<LedgerRequestException>(() => QaOps.ResolveBy(s, "Q2611_002", "Q2611_001", RelatedKind.ResolvedBy, null));  // すでに回答済み
        // 案がある協議は付随解決できない（採用案を決めるか取り下げ）。重複としての取り下げはできる
        Assert.Throws<LedgerRequestException>(() => QaOps.ResolveBy(s, "Q2611_003", "Q2611_001", RelatedKind.ResolvedBy, null));
        var dup = QaOps.ResolveBy(s, "Q2611_003", "Q2611_001", RelatedKind.Duplicate, null);
        Assert.Equal((QStatus.Withdrawn, "重複: Q2611_001"), (dup.Status, dup.WithdrawnReason));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Add_starts_a_new_question_with_the_next_id_parent_and_features()
    {
        var d = Imported(); var s = Session(d);
        Assert.Throws<LedgerRequestException>(() => QaOps.Add(s, " ", null, null, null));
        Assert.Throws<LedgerRequestException>(() => QaOps.Add(s, "新しい", null, "Q9999_001", null));
        Assert.Throws<LedgerRequestException>(() => QaOps.Add(s, "新しい", null, null, ["F9999_001"]));
        var q = QaOps.Add(s, "決定から出た新しい事項", "どうするか", "Q2611_001", ["F2611_001"]);
        Assert.Equal(("Q2611_054", QStatus.Unanswered, "Q2611_001", "tester"), (q.Id, q.Status, q.Parent, q.Asked!.By));
        var got = LedgerStore.Load(d).Discussions[q.Id];
        Assert.Equal(("F2611_001", QSourceKind.Manual), (Assert.Single(got.Refs).To, got.Source!.Kind));
        Assert.Equal("Q2611_055", QaOps.Add(s, "もう 1 件", null, null, null).Id);                  // 採番が進む
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Ripple_finds_settled_discussions_on_the_same_feature_and_forgets_them_once_judged_until_a_newer_decision()
    {
        var d = Imported(); var s = Session(d);
        var open = LedgerRipple.For(LedgerStore.Load(d), "Q2611_002", null);
        Assert.Equal(["Q2611_001", "Q2611_005"], open.Pairs.Select(p => p.Source).Order().ToArray());
        Assert.All(open.Pairs, p => Assert.Equal(("同じ機能", "F2611_001", "Q2611_002"), (p.Via, p.Feature, p.Subject)));
        // 決定の側から: 未決の Q2611_002 が出る。この決定を待つアイテムは波及先に出さない
        var down = LedgerRipple.For(LedgerStore.Load(d), "Q2611_001", null);
        Assert.Contains(down.Pairs, p => p.Subject == "Q2611_002");
        Assert.DoesNotContain(down.Items, i => LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(x => x.Id == i.Item).WaitingFor.Contains("Q2611_001"));
        // 確かめると出なくなる
        QaOps.Relate(s, "Q2611_002", "Q2611_001", RelatedKind.NotRelated, null);
        Assert.Equal(["Q2611_005"], LedgerRipple.For(LedgerStore.Load(d), "Q2611_002", null).Pairs.Select(p => p.Source).ToArray());
        // 相手の決定が、確かめた日より後なら、もう一度出る
        var snap = LedgerStore.Load(d);
        var q = snap.Discussions["Q2611_002"];
        snap.Discussions["Q2611_002"] = q with { Related = [q.Related[0] with { At = "2026-01-01T00:00:00+09:00" }] };
        Assert.Contains(LedgerRipple.For(snap, "Q2611_002", null).Pairs, p => p.Source == "Q2611_001");
        // データでつながる機能: 隣の機能の未決も、決定の波及先に出る
        var neighbors = new Dictionary<string, IReadOnlySet<string>> { ["F2611_001"] = new HashSet<string> { "F2611_002" }, ["F2611_002"] = new HashSet<string> { "F2611_001" } };
        var s2 = LedgerStore.Load(d);
        var other = s2.Discussions["Q2611_006"];
        s2.Discussions["Q2611_006"] = other with { Refs = [new QRef("F2611_002", Certainty.Confirmed, RefBasis.Manual)] };
        var viaData = LedgerRipple.For(s2, "Q2611_001", neighbors).Pairs.Single(p => p.Subject == "Q2611_006");
        Assert.Equal(("データでつながる機能", "F2611_002", "F2611_001"), (viaData.Via, viaData.Feature, viaData.ViaFeature));
        Assert.DoesNotContain(LedgerRipple.For(s2, "Q2611_001", null).Pairs, p => p.Subject == "Q2611_006");   // 解析が無ければ出さない
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Sweep_prompts_for_unjudged_pairs_and_stops_after_the_verdicts()
    {
        var d = Imported(); var s = Session(d);
        var f = LedgerSweep.Run(LedgerStore.Load(d), Today);
        Assert.Equal(2, f.Count(x => x.Code == "S_RELATED_DECISION" && x.Subject == "Q2611_002"));
        Assert.All(f.Where(x => x.Code == "S_RELATED_DECISION"), x => Assert.DoesNotContain("中断理由", x.Message));
        QaOps.Relate(s, "Q2611_002", "Q2611_001", RelatedKind.NotRelated, null);
        QaOps.Relate(s, "Q2611_002", "Q2611_005", RelatedKind.Related, null);
        Assert.DoesNotContain(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_RELATED_DECISION");
        TmpCopy.Rm(d);
    }

    // ---- 段階 C: 決定の反映と、決定が変わったときの確かめ直し（0.61A）----

    [Fact]
    public void Reflect_adds_an_item_based_on_the_adopted_alternative_and_only_once()
    {
        var d = Imported(); var s = Session(d);
        Assert.Throws<LedgerRequestException>(() => QaOps.Reflect(s, "Q2611_003", null, null));              // 決定済みではない
        QaOps.Decide(s, "Q2611_003", "A", null, null, null);
        Assert.Throws<LedgerRequestException>(() => QaOps.Reflect(s, "Q2611_003", null, null));              // 変更要求に結び付いていない
        QaOps.Link(s, "C2611_001", "Q2611_003");
        Assert.Contains(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_NO_REFLECT");
        Assert.Throws<LedgerRequestException>(() => QaOps.Reflect(s, "Q2611_003", "C2611_999", null));        // 結び付いた変更要求ではない
        var it = QaOps.Reflect(s, "Q2611_003", null, null);
        Assert.Equal(("Q2611_003-A", ItemStatus.NotStarted, ItemKind.Change), (it.DecidedBy, it.Status, it.Kind));
        Assert.StartsWith("決定（A 案）を反映する: ", it.Summary);
        Assert.Contains(LedgerStore.Load(d).ChangeRequests["C2611_001"].Items, x => x.Id == it.Id && x.DecidedBy == "Q2611_003-A");
        Assert.DoesNotContain(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_NO_REFLECT");   // 反映アイテムができて、指摘が消える
        Assert.Throws<LedgerRequestException>(() => QaOps.Reflect(s, "Q2611_003", null, null));              // すでにある
        Assert.DoesNotContain("\n", QaOps.DependentsOf(LedgerStore.Load(d), "Q2611_003-A").Select(x => LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(i => i.Id == x).Summary).First());
        Assert.Equal(["C2611_001-04"], QaOps.DependentsOf(LedgerStore.Load(d), "Q2611_003-A").Where(x => x == it.Id).ToArray());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Changing_a_decision_repoints_the_items_keeps_the_ledger_valid_and_asks_for_a_recheck_until_reconfirmed()
    {
        var d = Imported(); var s = Session(d);
        QaOps.Decide(s, "Q2611_003", "A", null, null, null);
        QaOps.Link(s, "C2611_001", "Q2611_003");
        var it = QaOps.Reflect(s, "Q2611_003", null, "しおりを自動で作る");
        ItemOps.SetStatus(s, it.Id, ItemStatus.Implemented);
        QaOps.Decide(s, "Q2611_003", "A", null, null, "同じ案のまま");                                       // 同じ案への決め直しは付け替えない
        Assert.DoesNotContain(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_DECISION_CHANGED");
        QaOps.Decide(s, "Q2611_003", "B", null, null, null);                                                  // 別の案に変える
        var after = LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(x => x.Id == it.Id);
        Assert.Equal(("Q2611_003-B", ItemStatus.Implemented), (after.DecidedBy, after.Status));                // 付け替わり、状態は変わらない
        Assert.StartsWith("決定が変わった", after.History.Last(h => h.Field == "decided_by").Reason);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);  // 食い違いのエラーにならない
        var f = Assert.Single(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_DECISION_CHANGED");
        Assert.Equal((it.Id, "Q2611_003", Severity.Warning), (f.Subject, f.Related, f.Severity));              // 実装済みなので警告
        // 確かめ直すと消える。2 回目・印のないアイテムは確かめ直せない
        ItemOps.ReconfirmDecision(s, it.Id);
        Assert.DoesNotContain(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_DECISION_CHANGED");
        Assert.Throws<LedgerRequestException>(() => ItemOps.ReconfirmDecision(s, it.Id));
        Assert.Throws<LedgerRequestException>(() => ItemOps.ReconfirmDecision(s, "C2611_001-01"));
        // 決め直すと、また印が付く（確かめ直しの記録より新しい付け替え）
        QaOps.Decide(s, "Q2611_003", "A", null, null, null);
        Assert.Single(LedgerSweep.Run(LedgerStore.Load(d), Today), x => x.Code == "S_DECISION_CHANGED");
        TmpCopy.Rm(d);
    }
}
