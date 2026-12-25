using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>開発アイテムの追加・状態の変更と、変更要求の状態の変更（spec 03 §3.6.6）。洗い出しの候補を経ない人が足すアイテム（まだコードが無い新しい仕事など）に使う。人の 1 つの決定 = 1 トランザクション。</summary>
public static class ItemOps
{
    /// <summary>
    /// 0.90A: 人が書いた開発アイテムの指定を ID にする。ID の形ならそのまま（台帳にあるかは操作が見る）、違えば取り込みの key（<c>import_key</c>）から引く。
    /// key は変更要求の中でだけ一意なので、2 件以上に当たれば候補を出して断る。
    /// </summary>
    public static string ResolveId(LedgerSnapshot snap, string text)
    {
        if (Ids.Item.IsMatch(text)) return text;
        var hits = snap.ChangeRequests.Values.SelectMany(c => c.Items).Where(i => i.ImportKey == text).Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
        return hits.Count switch
        {
            1 => hits[0],
            0 => throw new LedgerRequestException($"開発アイテムが見つかりません（ID は C2611_004-01 の形、または取り込みの key で指定してください）: {text}"),
            _ => throw new LedgerRequestException($"取り込みの key {text} のアイテムが {hits.Count} 件あります。ID で指定してください: {string.Join("・", hits)}"),
        };
    }

    static ChangeRequest OpenCr(LedgerSnapshot snap, string crId)
    {
        if (!Ids.C.IsMatch(crId)) throw new LedgerRequestException($"変更要求の ID の形が正しくありません（例 C2611_004）: {crId}");
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException($"{crId} は{Jp.Name(cr.Status)}です");
        return cr;
    }

    /// <summary>開発アイテムを足す。<paramref name="feature"/> は対象の機能 F（任意。台帳にあること）。状態は未着手・実装済み・テスト済みのどれかで始められる（すでに終わった仕事の記録用）。</summary>
    public static DevItem Add(LedgerSession session, string crId, string summary, ItemKind kind, string? feature = null, ItemStatus status = ItemStatus.NotStarted) =>
        session.Run(LogOpType.ItemAdd, (snap, ctx) =>
        {
            var cr = OpenCr(snap, crId);
            if (string.IsNullOrWhiteSpace(summary)) throw new LedgerRequestException("アイテムの要約が空です");
            if (status is not (ItemStatus.NotStarted or ItemStatus.Implemented or ItemStatus.Tested)) throw new LedgerRequestException("追加できる状態は 未着手・実装済み・テスト済み です（協議待ちは `trace qa wait`）");
            if (feature is not null && !snap.Features.ContainsKey(feature)) throw new LedgerRequestException($"機能が台帳にありません: {feature}");
            var n = cr.Items.Select(i => int.TryParse(i.Id[(i.Id.LastIndexOf('-') + 1)..], out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1;
            var item = new DevItem
            {
                Id = $"{cr.Id}-{n:D2}", Kind = kind, Summary = summary.Trim(), Function = feature, Status = status, Created = ctx.Stamp,
                History = [new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(status), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
            };
            var plan = new OpPlan();
            plan.Put(cr with { Items = [.. cr.Items, item], Updated = ctx.Stamp });
            return (plan, item);
        });

    /// <summary>
    /// 決定の変更を確かめ直す（<c>trace item reconfirm</c>）。決定が変わって <c>decided_by</c> が付け替わったアイテムを、人が見直した印として、
    /// <c>decided_by</c> の履歴に from と to が同じ値の 1 件を足す（状態は変えない）。点検（S_DECISION_CHANGED）はこれで消える。コード・見失いの確かめ直しは未実装。
    /// </summary>
    public static DevItem ReconfirmDecision(LedgerSession session, string itemId) =>
        session.Run(LogOpType.ItemReconfirm, (snap, ctx) =>
        {
            if (!Ids.Item.IsMatch(itemId)) throw new LedgerRequestException($"開発アイテムの ID の形が正しくありません（例 C2611_004-01）: {itemId}");
            var crId = Ids.ParentOfItem(itemId);
            if (!snap.ChangeRequests.TryGetValue(crId, out var cr) || cr.Items.All(i => i.Id != itemId)) throw new LedgerRequestException($"開発アイテムが台帳にありません: {itemId}");
            DevItem? done = null;
            var items = cr.Items.Select(i =>
            {
                if (i.Id != itemId) return i;
                var last = i.History.LastOrDefault(h => h.Field == "decided_by");
                if (i.DecidedBy is null || last?.Reason is not { } r || !r.StartsWith(QaOps.DecisionChangedReason, StringComparison.Ordinal))
                    throw new LedgerRequestException($"{itemId} に、確かめ直すもの（決定が変わった印）はありません");
                done = i with { History = [.. i.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "decided_by", From = i.DecidedBy, To = i.DecidedBy, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = "決定の変更を確かめ直した" }] };
                return done;
            }).ToList();
            var plan = new OpPlan();
            plan.Put(cr with { Items = items, Updated = ctx.Stamp });
            return (plan, done!);
        });

    /// <summary>開発アイテムの状態を変える（未着手・実装済み・テスト済み・対象外。対象外は理由が必須）。協議待ちは `trace qa wait`、確認済みは確認の記録が要るので別の操作。履歴に残る。</summary>
    public static DevItem SetStatus(LedgerSession session, string itemId, ItemStatus status, string? reason = null) =>
        session.Run(LogOpType.ItemStatus, (snap, ctx) =>
        {
            if (!Ids.Item.IsMatch(itemId)) throw new LedgerRequestException($"開発アイテムの ID の形が正しくありません（例 C2611_004-01）: {itemId}");
            var cr = OpenCr(snap, Ids.ParentOfItem(itemId));
            var it = cr.Items.FirstOrDefault(i => i.Id == itemId) ?? throw new LedgerRequestException($"開発アイテムが台帳にありません: {itemId}");
            if (status is ItemStatus.Waiting or ItemStatus.Verified) throw new LedgerRequestException($"「{Jp.Name(status)}」はこの操作では設定できません（協議待ちは `trace qa wait`、確認済みは確認の記録が要ります）");
            if (status == ItemStatus.OutOfScope && string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("対象外には理由を 1 行残してください（--reason）");
            if (it.Status == status) throw new LedgerRequestException($"すでに「{Jp.Name(status)}」です");
            var next = it with
            {
                Status = status, Reason = status == ItemStatus.OutOfScope ? reason!.Trim() : null, Verified = null,
                WaitingFor = status == ItemStatus.NotStarted ? it.WaitingFor : [],
                History = [.. it.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(it.Status), To = Jp.Name(status), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() }],
            };
            var plan = new OpPlan();
            plan.Put(cr with { Items = [.. cr.Items.Select(i => i.Id == itemId ? next : i)], Updated = ctx.Stamp });
            return (plan, next);
        });

    /// <summary>変更要求の状態を変える（起票・洗い出し中・対応中。完了・中止は完了判定が要るので別の操作）。履歴に残る。</summary>
    public static ChangeRequest SetCrStatus(LedgerSession session, string crId, CrStatus status, string? reason = null) =>
        session.Run(LogOpType.CrStatus, (snap, ctx) =>
        {
            var cr = OpenCr(snap, crId);
            if (status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException("完了・中止は別の操作です（完了: `trace cr close`、中止: `trace cr cancel`）");
            if (cr.Status == status) throw new LedgerRequestException($"すでに「{Jp.Name(status)}」です");
            var next = cr with
            {
                Status = status, Updated = ctx.Stamp,
                History = [.. cr.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(cr.Status), To = Jp.Name(status), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim() }],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });
}
