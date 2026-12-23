using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Verify;

/// <summary>開発アイテムにする提案（<see cref="VerifyCr.ItemsFor"/>）。Kind は 追加テスト / 影響確認。</summary>
public sealed record VerifyItemProposal(ItemKind Kind, string Summary, string Reason);

/// <summary>
/// 0.67A（FN-14 の段 2、spec 04 §4.9）: 変更要求と照合をつなぐ純粋関数。
/// 変更 = 変更要求の振り分けで「対象」にした関数（と、開発アイテムの位置〔anchor〕のある変更箇所）。
/// 足りない確認 → 開発アイテムの提案（人が `--apply` で足す。同じ要約のアイテムがあれば足さない）。
/// </summary>
public static class VerifyCr
{
    /// <summary>変更要求から照合の変更を作る。部品の ID は「ファイル|型.メンバー」（記号の短い名前）。At は最後の振り分けの日（古いの判定）。</summary>
    public static VerifyChange ChangeFrom(ChangeRequest cr, string? root = null)
    {
        var anchors = cr.Screening.Where(s => s.Decision == Decision.Target && s.Target.Anchor is not null).Select(s => s.Target.Anchor!)
            .Concat(cr.Items.Where(i => i.Kind == ItemKind.Change && i.Status != ItemStatus.OutOfScope && i.Anchor is not null).Select(i => i.Anchor!))
            .Where(a => a.Symbol is not null && (root is null || a.Root == root));
        var units = anchors.Select(a => $"{a.File}|{VerifyEngine.Short(a.Symbol!)}").Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var at = cr.Screening.Where(s => s.Decision == Decision.Target).Select(s => s.Decided.At).Where(x => x.Length >= 10).Select(x => x[..10])
            .DefaultIfEmpty(null).Max(StringComparer.Ordinal);
        return new VerifyChange(cr.Id, cr.Title, units, null, at);
    }

    /// <summary>照合の指摘 → 開発アイテムの提案。シナリオが無い確認点・変更を実行するシナリオが無い → 追加テスト、流すシナリオの記録が無い・古い・通っていない → 影響確認。</summary>
    public static List<VerifyItemProposal> ItemsFor(VerifyAssessment a, IEnumerable<DevItem> existing)
    {
        var have = existing.Select(i => i.Summary.Trim()).ToHashSet(StringComparer.Ordinal);
        var outList = new List<VerifyItemProposal>();
        void Add(ItemKind k, string summary, string reason)
        {
            if (have.Add(summary)) outList.Add(new VerifyItemProposal(k, summary, reason));
        }
        foreach (var f in a.Findings)
            switch (f.Kind)
            {
                case "シナリオなし" when f.Point is not null:
                    Add(ItemKind.AddTest, $"StateScope の確認点 {f.Point} を見るシナリオを足す（動作確認の充分性）", f.Kind); break;
                case "実行するシナリオなし":
                    Add(ItemKind.AddTest, "変更した処理を実行する StateScope のシナリオを足す（動作確認の充分性）", f.Kind); break;
                case VerifyEngine.TestReachKind:   // 0.84A: 届かない部品の名前ごとに 1 件（同じ要約は足さない）
                    Add(ItemKind.AddTest, $"単体テストが届くようにする: {f.Point}（単体テストの届き方）", f.Kind); break;
            }
        // 流すシナリオは、記録が無い・古い・通っていないものを 1 件ずつ（同じシナリオの指摘はまとめる）
        foreach (var s in a.Plan)
        {
            var kinds = a.Findings.Where(f => f.Scenario == s && f.Kind is "実行の記録なし" or "古い" or "通っていない" or "通っていない（確認点）").Select(f => f.Kind).Distinct().ToList();
            if (kinds.Count > 0) Add(ItemKind.Impact, $"StateScope のシナリオ {s} を流して確かめる（動作確認の充分性）", string.Join("・", kinds));
        }
        return outList;
    }
}
