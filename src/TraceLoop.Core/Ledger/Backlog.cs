namespace TraceLoop.Core.Ledger;

public sealed record BacklogItem(string Id, ItemKind Kind, ItemStatus Status, string Summary, string? Feature);
public sealed record BacklogQuestion(string Id, string Title, QStatus Status);

/// <summary>終わっていない変更要求ごとの、未了のアイテムと未決の協議。<see cref="Id"/> が空なら「変更要求に結び付いていない未決の協議」。</summary>
public sealed record BacklogGroup(string Id, string Title, CrStatus? Status, IReadOnlyList<BacklogItem> Items, IReadOnlyList<BacklogQuestion> Questions);

/// <summary>
/// 未完了事項（バックログ）の一覧（spec 04 §4.8、[仮案-16] の「未了のアイテム ＋ 未決の協議」。不合格・未実施の検査は検査事項の生成〔未実装〕のあとに足す）。
/// 台帳を読むだけで、何も保存しない。未了 = 確認済み・対象外 でないアイテム（実装済み・テスト済みの「確認待ち」を含む）。未決 = 未回答・案提示・保留。
/// </summary>
public static class BacklogView
{
    public static IReadOnlyList<BacklogGroup> Compute(LedgerSnapshot snap)
    {
        static bool OpenQ(Discussion d) => d.Status is QStatus.Unanswered or QStatus.Proposed or QStatus.Deferred;
        var groups = new List<BacklogGroup>();
        var inCr = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in snap.ChangeRequests.Values.Where(c => c.Status is not (CrStatus.Done or CrStatus.Cancelled)).OrderBy(c => c.Id, StringComparer.Ordinal))
        {
            var items = c.Items.Where(i => i.Status is not (ItemStatus.Verified or ItemStatus.OutOfScope))
                .Select(i => new BacklogItem(i.Id, i.Kind, i.Status, i.Summary, i.Function)).ToList();
            var qs = c.Questions.Where(q => snap.Discussions.TryGetValue(q, out var d) && OpenQ(d))
                .Select(q => new BacklogQuestion(q, snap.Discussions[q].Title, snap.Discussions[q].Status)).ToList();
            foreach (var q in c.Questions) inCr.Add(q);
            if (items.Count + qs.Count > 0) groups.Add(new BacklogGroup(c.Id, c.Title, c.Status, items, qs));
        }
        var loose = snap.Discussions.Values.Where(d => OpenQ(d) && !inCr.Contains(d.Id)).OrderBy(d => d.Id, StringComparer.Ordinal)
            .Select(d => new BacklogQuestion(d.Id, d.Title, d.Status)).ToList();
        if (loose.Count > 0) groups.Add(new BacklogGroup("", "変更要求に結び付いていない未決の協議", null, [], loose));
        return groups;
    }
}
