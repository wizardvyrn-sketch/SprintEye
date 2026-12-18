using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>完了判定の結果。<see cref="Blockers"/> は、閉じるのを止めているもの（人が読む 1 行ずつ）。</summary>
public sealed record CloseCheck(bool Complete, IReadOnlyList<string> Blockers);

/// <summary>
/// 変更要求を閉じる（完了・中止）・持ち越し（バックログ）・アイテムの確認済み（spec 03 §3.5 の完了判定、spec 04 §4.8）。
/// 完了判定は台帳から<b>導出</b>し、保存するのは「閉じた」事実（<c>closed</c>）だけ。人の 1 つの決定 = 1 トランザクション。
/// </summary>
public static class CrOps
{
    static bool IsOpenQuestion(Discussion d) => d.Status is QStatus.Unanswered or QStatus.Proposed or QStatus.Deferred;
    static bool IsFinished(DevItem i) => i.Status is ItemStatus.Verified or ItemStatus.OutOfScope;

    /// <summary>
    /// 完了判定（spec 03 §3.5）: 全アイテムが「確認済み」か「対象外」・紐づく協議がすべて決定（回答済み・取り下げを含む。<b>保留は未決として数える</b>）・
    /// 決定が変わって確かめ直していないアイテムがない。<paramref name="carriedQuestions"/> は、持ち越し先に移した協議（数えない）。
    /// </summary>
    public static CloseCheck Evaluate(LedgerSnapshot snap, ChangeRequest cr, IReadOnlySet<string>? carriedQuestions = null)
    {
        var b = new List<string>();
        foreach (var i in cr.Items.Where(i => !IsFinished(i))) b.Add($"アイテム {i.Id}（{Jp.Name(i.Status)}）");
        foreach (var q in cr.Questions)
            if (carriedQuestions?.Contains(q) != true && snap.Discussions.TryGetValue(q, out var d) && IsOpenQuestion(d)) b.Add($"協議 {q}（{Jp.Name(d.Status)}）");
        foreach (var i in cr.Items.Where(i => i.Status == ItemStatus.Verified))
            if (i.History.LastOrDefault(h => h.Field == "decided_by")?.Reason is { } r && r.StartsWith(QaOps.DecisionChangedReason, StringComparison.Ordinal))
                b.Add($"アイテム {i.Id}（決定が変わった・確かめ直し待ち。`trace item reconfirm`）");
        return new CloseCheck(b.Count == 0, b);
    }

    static ChangeRequest Live(LedgerSnapshot snap, string crId)
    {
        if (!Ids.C.IsMatch(crId)) throw new LedgerRequestException($"変更要求の ID の形が正しくありません（例 C2611_004）: {crId}");
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException($"{crId} はすでに{Jp.Name(cr.Status)}です");
        return cr;
    }

    static HistoryEntry Status(OpContext ctx, string from, string to, string? reason) =>
        new() { At = ctx.At, By = ctx.User, Field = "status", From = from, To = to, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() };

    static int NextItemNo(ChangeRequest cr) => cr.Items.Select(i => int.TryParse(i.Id[(i.Id.LastIndexOf('-') + 1)..], out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1;

    /// <summary>
    /// 変更要求を完了にする（<c>trace cr close</c>）。完了判定を満たしていればそのまま閉じる。満たさないときは、
    /// <paramref name="carryOver"/>（持ち越し先の変更要求の ID、または新しく作る変更要求の題名）で未了のアイテム・未決の協議を移すか、
    /// <paramref name="force"/> と理由で強制して閉じる（<c>closed.forced</c> に残り、点検が拾える）。
    /// </summary>
    public static ChangeRequest Close(LedgerSession session, string crId, bool force, string? reason, string? carryOver) =>
        session.Run(LogOpType.CrClose, (snap, ctx) =>
        {
            var cr = Live(snap, crId);
            if (force && string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("強制して閉じるときは理由を残してください（--reason）");
            if (force && carryOver is not null) throw new LedgerRequestException("--force と --carry-over は同時に使えません（持ち越すか、強制して閉じるかのどちらか）");
            var plan = new OpPlan();
            var carriedQ = new HashSet<string>(StringComparer.Ordinal);
            var closeReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
            var items = cr.Items;

            if (carryOver is not null)
            {
                var unfinished = cr.Items.Where(i => !IsFinished(i)).ToList();
                var openQ = cr.Questions.Where(q => snap.Discussions.TryGetValue(q, out var d) && IsOpenQuestion(d)).ToList();
                if (unfinished.Count + openQ.Count == 0) throw new LedgerRequestException("持ち越すものがありません（アイテムは終わっていて、協議も決まっています。--carry-over なしで閉じられます）");

                ChangeRequest target;
                if (Ids.C.IsMatch(carryOver))
                {
                    target = Live(snap, carryOver);
                    if (target.Id == cr.Id) throw new LedgerRequestException("持ち越し先に、閉じる変更要求自身は指定できません");
                }
                else
                {
                    var yymm = LedgerOps.YyMm(ctx.Now);
                    var n = IdAllocator.Next(snap, 'C', yymm);
                    target = new ChangeRequest
                    {
                        Id = IdAllocator.Format('C', yymm, n), Title = carryOver.Trim(), Background = $"{cr.Id} から持ち越したもの（バックログ）", Status = CrStatus.Filed, Created = ctx.Stamp,
                        History = [Status(ctx, "", Jp.Name(CrStatus.Filed), $"持ち越し先として起票（元 {cr.Id}）") with { From = null }],
                    };
                    plan.Put(IdAllocator.Advance(snap, 'C', yymm, n));
                }

                var moved = new List<DevItem>();
                var closedItems = new List<DevItem>();
                var no = NextItemNo(target);
                foreach (var i in cr.Items)
                {
                    if (IsFinished(i)) { closedItems.Add(i); continue; }
                    var stillWaiting = i.WaitingFor.Where(q => snap.Discussions.TryGetValue(q, out var d) && IsOpenQuestion(d)).ToList();
                    var st = i.Status == ItemStatus.Waiting && stillWaiting.Count == 0 ? ItemStatus.NotStarted : i.Status;
                    var ni = new DevItem
                    {
                        Id = $"{target.Id}-{no++:D2}", Kind = i.Kind, Summary = i.Summary, Function = i.Function, Anchor = i.Anchor, Test = i.Test, Document = i.Document,
                        Status = st, WaitingFor = st == ItemStatus.Waiting ? stillWaiting : [], DecidedBy = i.DecidedBy, Evidence = i.Evidence, Notes = i.Notes, Created = ctx.Stamp,
                        History = [Status(ctx, "", Jp.Name(st), $"持ち越し（元 {i.Id}）") with { From = null }],
                    };
                    moved.Add(ni);
                    closedItems.Add(i with
                    {
                        Status = ItemStatus.OutOfScope, Reason = $"持ち越し → {ni.Id}", WaitingFor = [],
                        History = [.. i.History, Status(ctx, Jp.Name(i.Status), Jp.Name(ItemStatus.OutOfScope), $"持ち越し → {ni.Id}")],
                    });
                }
                carriedQ.UnionWith(openQ);
                plan.Put(target with
                {
                    Items = [.. target.Items, .. moved], Questions = [.. target.Questions, .. openQ.Where(q => !target.Questions.Contains(q))], Updated = ctx.Stamp,
                });
                items = closedItems;
                closeReason = $"持ち越し: {target.Id}（アイテム {moved.Count} 件・協議 {openQ.Count} 件）";
            }

            var after = cr with { Items = items };
            var check = Evaluate(snap, after, carriedQ);
            if (!check.Complete && !force)
                throw new LedgerRequestException($"完了判定を満たしていません（{check.Blockers.Count} 件）: {string.Join("、", check.Blockers.Take(6))}{(check.Blockers.Count > 6 ? "、ほか" : "")}。"
                    + "終わらせるか、`--carry-over <変更要求の ID か新しい題名>` で持ち越すか、`--force --reason …` で強制して閉じてください");
            var closed = new Closed(ctx.User, ctx.At, check.Complete ? null : true, closeReason);
            var next = after with
            {
                Status = CrStatus.Done, Closed = closed, Updated = ctx.Stamp,
                History = [.. cr.History, Status(ctx, Jp.Name(cr.Status), Jp.Name(CrStatus.Done), check.Complete ? closeReason : $"強制して閉じた: {closeReason}")],
            };
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>変更要求を中止する（<c>trace cr cancel</c>。理由が必須）。アイテム・協議はそのまま残る。</summary>
    public static ChangeRequest Cancel(LedgerSession session, string crId, string? reason) =>
        session.Run(LogOpType.CrCancel, (snap, ctx) =>
        {
            var cr = Live(snap, crId);
            if (string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("中止には理由を残してください（--reason）");
            var next = cr with
            {
                Status = CrStatus.Cancelled, Closed = new Closed(ctx.User, ctx.At, null, reason.Trim()), Updated = ctx.Stamp,
                History = [.. cr.History, Status(ctx, Jp.Name(cr.Status), Jp.Name(CrStatus.Cancelled), reason)],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>確認済みにできる状態。実装済み・テスト済み。確認方法「整理」（動作は確認していない。B）は、未着手のものも整理で完了にできる。</summary>
    public static bool CanVerify(DevItem it, VerifyMethod method) =>
        it.Status is ItemStatus.Implemented or ItemStatus.Tested || method == VerifyMethod.Cleanup && it.Status == ItemStatus.NotStarted;

    /// <summary>1 件を確認済みにした新しい値（書かない）。確認できない状態なら断る。</summary>
    internal static DevItem VerifyItem(DevItem it, VerifyMethod method, string? note, OpContext ctx)
    {
        if (!CanVerify(it, method))
            throw new LedgerRequestException($"{it.Id} は「{Jp.Name(it.Status)}」です（確認済みにできるのは 実装済み・テスト済み のものだけ。整理（--method 整理）なら未着手も可）");
        return it with
        {
            Status = ItemStatus.Verified, Verified = new Verified(ctx.User, ctx.At, method, string.IsNullOrWhiteSpace(note) ? null : note.Trim()),
            History = [.. it.History, Status(ctx, Jp.Name(it.Status), Jp.Name(ItemStatus.Verified), $"確認方法: {Jp.Name(method)}")],
        };
    }

    /// <summary>
    /// 閉じた変更要求（完了・中止）を開き直す（<c>trace cr reopen</c>、D）。理由が必須で、履歴に残る。状態は「対応中」に戻り、閉じた記録（<c>closed</c>）は消える
    /// （閉じたときの事実は履歴に残っている）。アイテム・協議は変えない。
    /// </summary>
    public static ChangeRequest Reopen(LedgerSession session, string crId, string? reason) =>
        session.Run(LogOpType.CrReopen, (snap, ctx) =>
        {
            if (!Ids.C.IsMatch(crId)) throw new LedgerRequestException($"変更要求の ID の形が正しくありません（例 C2611_004）: {crId}");
            if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
            if (cr.Status is not (CrStatus.Done or CrStatus.Cancelled)) throw new LedgerRequestException($"{crId} は「{Jp.Name(cr.Status)}」で、閉じていません");
            if (string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("開き直すには理由を残してください（--reason）");
            var next = cr with
            {
                Status = CrStatus.InProgress, Closed = null, Updated = ctx.Stamp,
                History = [.. cr.History, Status(ctx, Jp.Name(cr.Status), Jp.Name(CrStatus.InProgress), $"開き直し: {reason.Trim()}")],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>開発アイテムを確認済みにする（<c>trace item verify</c>）。実装済み・テスト済みのものを、人が実機・レビューで確かめた記録（確認者・日時・方法）つきで。</summary>
    public static DevItem Verify(LedgerSession session, string itemId, VerifyMethod method, string? note) =>
        session.Run(LogOpType.ItemVerify, (snap, ctx) =>
        {
            if (!Ids.Item.IsMatch(itemId)) throw new LedgerRequestException($"開発アイテムの ID の形が正しくありません（例 C2611_004-01）: {itemId}");
            var cr = Live(snap, Ids.ParentOfItem(itemId));
            var it = cr.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new LedgerRequestException($"開発アイテムが台帳にありません: {itemId}");
            var next = VerifyItem(it, method, note, ctx);
            var plan = new OpPlan();
            plan.Put(cr with { Items = [.. cr.Items.Select(i => i.Id == itemId ? next : i)], Updated = ctx.Stamp });
            return (plan, next);
        });
}
