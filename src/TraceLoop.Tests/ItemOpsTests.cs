using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>開発アイテムの追加・状態の変更・変更要求の状態の変更（洗い出しを経ない仕事の記録）。</summary>
public class ItemOpsTests
{
    static LedgerSession Session(string d) => new(d, userName: () => "tester");

    [Fact]
    public void Add_numbers_after_the_existing_items_and_records_the_start_status_in_the_history()
    {
        var d = TmpCopy.Ledger("traceloop-item-");
        var it = ItemOps.Add(Session(d), "C2611_001", "新しい仕事", ItemKind.AddTest, "F2611_002", ItemStatus.Implemented);
        Assert.Equal("C2611_001-04", it.Id);                                       // 見本は 01〜03 まで
        var back = LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(i => i.Id == it.Id);
        Assert.Equal((ItemKind.AddTest, ItemStatus.Implemented, "F2611_002"), (back.Kind, back.Status, back.Function));
        Assert.Equal("実装済み", back.History.Single().To);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        Assert.Throws<LedgerRequestException>(() => ItemOps.Add(Session(d), "C2611_001", "  ", ItemKind.Change));                                  // 要約が空
        Assert.Throws<LedgerRequestException>(() => ItemOps.Add(Session(d), "C2611_001", "x", ItemKind.Change, "F2611_404"));                      // 無い機能
        Assert.Throws<LedgerRequestException>(() => ItemOps.Add(Session(d), "C2611_001", "x", ItemKind.Change, null, ItemStatus.Waiting));         // 協議待ちは qa wait
        Assert.Throws<LedgerRequestException>(() => ItemOps.Add(Session(d), "C2611_404", "x", ItemKind.Change));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Status_changes_are_recorded_and_out_of_scope_needs_a_reason_and_waiting_is_not_set_here()
    {
        var d = TmpCopy.Ledger("traceloop-item-");
        var s = Session(d);
        var r = ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.Implemented);
        Assert.Equal(ItemStatus.Implemented, r.Status);
        Assert.Equal(("未着手", "実装済み"), (r.History.Last().From, r.History.Last().To));
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.OutOfScope));                  // 理由なし
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.Implemented));                 // すでに
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.Waiting));
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.Verified));
        var oos = ItemOps.SetStatus(s, "C2611_001-03", ItemStatus.OutOfScope, "この変更では扱わない");
        Assert.Equal("この変更では扱わない", oos.Reason);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Cr_status_moves_between_open_states_and_refuses_done_and_cancelled()
    {
        var d = TmpCopy.Ledger("traceloop-item-");
        var s = Session(d);
        var cr = LedgerOps.RegisterChangeRequest(s, "検索を直す");
        var r = ItemOps.SetCrStatus(s, cr.Id, CrStatus.InProgress, "着手");
        Assert.Equal(CrStatus.InProgress, r.Status);
        Assert.Equal("着手", r.History.Last().Reason);
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetCrStatus(s, cr.Id, CrStatus.Done));
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetCrStatus(s, cr.Id, CrStatus.InProgress));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }
}
