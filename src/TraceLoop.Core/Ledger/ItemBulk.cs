using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>開発アイテムの選び方（一括の操作用）。変更要求の指定は必須（台帳全体を 1 回で動かさない）。<see cref="Contains"/> は要約に含まれる文字（大文字小文字は区別しない）。</summary>
public sealed record ItemFilter(string Cr, IReadOnlyList<ItemStatus> Statuses, string? Contains, ItemKind? Kind, string? Feature);

/// <summary>一括の操作（spec 04 §4.8、D）: 1 回の操作 = 1 トランザクション。1 件でも断る理由があれば全体を断る（途中までは書かない）。</summary>
public static class ItemBulk
{
    /// <summary>条件に合うアイテム（ID 順）。閉じた変更要求は選べない（先に開き直す）。</summary>
    public static IReadOnlyList<DevItem> Select(LedgerSnapshot snap, ItemFilter f)
    {
        if (!Ids.C.IsMatch(f.Cr)) throw new LedgerRequestException($"変更要求の ID の形が正しくありません（例 C2611_004）: {f.Cr}");
        if (!snap.ChangeRequests.TryGetValue(f.Cr, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {f.Cr}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException($"{f.Cr} はすでに{Jp.Name(cr.Status)}です（先に `trace cr reopen` で開き直してください）");
        return [.. cr.Items.Where(i =>
                (f.Statuses.Count == 0 || f.Statuses.Contains(i.Status))
                && (f.Contains is null || i.Summary.Contains(f.Contains, StringComparison.OrdinalIgnoreCase))
                && (f.Kind is null || i.Kind == f.Kind)
                && (f.Feature is null || i.Function == f.Feature))
            .OrderBy(i => i.Id, StringComparer.Ordinal)];
    }

    static (string Cr, List<DevItem> Items) Load(LedgerSnapshot snap, IReadOnlyList<string> ids, out ChangeRequest cr)
    {
        if (ids.Count == 0) throw new LedgerRequestException("対象のアイテムがありません");
        var crId = Ids.ParentOfItem(ids[0]);
        if (ids.Any(i => !Ids.Item.IsMatch(i) || Ids.ParentOfItem(i) != crId)) throw new LedgerRequestException("一括の操作は 1 つの変更要求のアイテムだけに使えます");
        if (!snap.ChangeRequests.TryGetValue(crId, out cr!)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException($"{crId} はすでに{Jp.Name(cr.Status)}です");
        var set = ids.ToHashSet(StringComparer.Ordinal);
        var items = cr.Items.Where(i => set.Contains(i.Id)).ToList();
        if (items.Count != set.Count) throw new LedgerRequestException($"開発アイテムが台帳にありません: {string.Join("、", set.Except(items.Select(i => i.Id)).Take(3))}");
        return (crId, items);
    }

    static ChangeRequest Replace(ChangeRequest cr, IEnumerable<DevItem> changed, OpContext ctx)
    {
        var by = changed.ToDictionary(i => i.Id, StringComparer.Ordinal);
        return cr with { Items = [.. cr.Items.Select(i => by.GetValueOrDefault(i.Id, i))], Updated = ctx.Stamp };
    }

    /// <summary>まとめて確認済みにする。1 件でも確認できない状態なら、全体を断る（件数と最初の例を出す）。</summary>
    public static IReadOnlyList<DevItem> VerifyMany(LedgerSession session, IReadOnlyList<string> ids, VerifyMethod method, string? note) =>
        session.Run(LogOpType.ItemBulk, (snap, ctx) =>
        {
            Load(snap, ids, out var cr);
            var items = cr.Items.Where(i => ids.Contains(i.Id)).ToList();
            var bad = items.Where(i => !CrOps.CanVerify(i, method)).ToList();
            if (bad.Count > 0) throw new LedgerRequestException($"確認済みにできない状態のアイテムが {bad.Count} 件あります（例 {bad[0].Id} は「{Jp.Name(bad[0].Status)}」）。条件で状態を絞ってください");
            var next = items.Select(i => CrOps.VerifyItem(i, method, note, ctx)).ToList();
            var plan = new OpPlan();
            plan.Put(Replace(cr, next, ctx));
            return (plan, (IReadOnlyList<DevItem>)next);
        });

    /// <summary>まとめて状態を変える（未着手・実装済み・テスト済み・対象外。対象外は理由が必須）。</summary>
    public static IReadOnlyList<DevItem> SetStatusMany(LedgerSession session, IReadOnlyList<string> ids, ItemStatus status, string? reason) =>
        session.Run(LogOpType.ItemBulk, (snap, ctx) =>
        {
            Load(snap, ids, out var cr);
            if (status is ItemStatus.Waiting or ItemStatus.Verified) throw new LedgerRequestException($"「{Jp.Name(status)}」はこの操作では設定できません（協議待ちは `trace qa wait`、確認済みは `trace item verify`）");
            if (status == ItemStatus.OutOfScope && string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("対象外には理由を 1 行残してください（--reason）");
            var items = cr.Items.Where(i => ids.Contains(i.Id)).ToList();
            var same = items.Where(i => i.Status == status).ToList();
            if (same.Count > 0) throw new LedgerRequestException($"すでに「{Jp.Name(status)}」のアイテムが {same.Count} 件あります（例 {same[0].Id}）。条件で絞ってください");
            var next = items.Select(it => it with
            {
                Status = status, Reason = status == ItemStatus.OutOfScope ? reason!.Trim() : null, Verified = null,
                WaitingFor = status == ItemStatus.NotStarted ? it.WaitingFor : [],
                History = [.. it.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(it.Status), To = Jp.Name(status), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() }],
            }).ToList();
            var plan = new OpPlan();
            plan.Put(Replace(cr, next, ctx));
            return (plan, (IReadOnlyList<DevItem>)next);
        });
}
