namespace TraceLoop.Core.Ledger;

/// <summary>確認の組: 未決の協議 <see cref="Subject"/> を、結論の出た協議 <see cref="Source"/> に照らして確かめる。<see cref="Via"/> はつながりの根拠（同じ機能／データでつながる機能）。</summary>
public sealed record RipplePair(string Subject, string Source, string Via, string Feature, string? ViaFeature, string SourceStatus, string SourceOn);

/// <summary>決定・回答が関係しそうな開発アイテム（終わっていない変更要求の、まだ終わっていないアイテム）。</summary>
public sealed record RippleItem(string Item, string Cr, string Via, string Feature, string? ViaFeature, string Status);

/// <summary>
/// 決定・回答の波及先（spec 04 §4.6 段階 B）。協議と機能のつながり（<c>refs</c>・待っているアイテムの機能）と、機能どうしのデータでのつながり
/// （解析があるとき）から、「この決定が効くかもしれない」未決の協議・アイテムを出す。<b>断定しない</b>（確認を促すだけ）。人が確かめた結果は
/// 協議の <c>related[]</c> に残り、<c>at</c> より後に相手の決定が出るまで、同じ組を出さない。何も書かない。
/// </summary>
public static class LedgerRipple
{
    static bool IsOpen(QStatus s) => s is QStatus.Unanswered or QStatus.Proposed;
    static bool IsConcluded(QStatus s) => s is QStatus.Decided or QStatus.Answered;
    static string DateOf(string? at) => at is { Length: >= 10 } ? at[..10] : "";

    /// <summary>結論が出た日（決定の日、回答済みにした日。分からなければ更新日）。</summary>
    public static string ConcludedOn(Discussion q) => q.Status switch
    {
        QStatus.Decided => DateOf(q.Decision?.At),
        QStatus.Answered => DateOf(q.History.LastOrDefault(h => h.Field == "status" && h.To == Jp.Name(QStatus.Answered))?.At ?? q.Updated?.At),
        _ => DateOf(q.Updated?.At),
    };

    /// <summary>協議ごとに関係する機能（<c>refs</c> の F と、この協議を待つアイテムの機能）。台帳全体を 1 回走査して作る（協議 × アイテムの総当たりにしない）。</summary>
    public static Dictionary<string, HashSet<string>> FeatureMap(LedgerSnapshot s)
    {
        var map = s.Discussions.Values.ToDictionary(q => q.Id, q => new HashSet<string>(q.Refs.Select(x => x.To).Where(id => s.Features.ContainsKey(id))));
        foreach (var it in s.ChangeRequests.Values.SelectMany(c => c.Items).Where(i => i.Function is not null && s.Features.ContainsKey(i.Function)))
            foreach (var w in it.WaitingFor) if (map.TryGetValue(w, out var set)) set.Add(it.Function!);
        return map;
    }

    static (string Via, string Feature, string? ViaFeature)? Link(HashSet<string> a, HashSet<string> b, IReadOnlyDictionary<string, IReadOnlySet<string>>? neighbors)
    {
        var common = a.Intersect(b).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
        if (common is not null) return ("同じ機能", common, null);
        if (neighbors is null) return null;
        foreach (var f in a.OrderBy(x => x, StringComparer.Ordinal))
            if (neighbors.TryGetValue(f, out var ns) && b.FirstOrDefault(g => ns.Contains(g)) is { } g) return ("データでつながる機能", f, g);
        return null;
    }

    /// <summary>人が確かめ済みか（相手 <paramref name="source"/> の結論の日以降に、関連を記録している）。</summary>
    static bool Judged(Discussion subject, Discussion source) =>
        subject.Related.FirstOrDefault(r => r.To == source.Id) is { } r && string.CompareOrdinal(DateOf(r.At), ConcludedOn(source)) >= 0;

    /// <summary>未決の <paramref name="subject"/> に対する、結論済みの協議の組。結論の日が、質問した日以降のものだけ（後から決まったもの）。</summary>
    static IEnumerable<RipplePair> PairsFor(Dictionary<string, HashSet<string>> feats, Discussion subject, IEnumerable<Discussion> sources, IReadOnlyDictionary<string, IReadOnlySet<string>>? neighbors)
    {
        var fx = feats[subject.Id];
        if (fx.Count == 0) yield break;
        var asked = DateOf(subject.Asked?.At);
        foreach (var y in sources)
        {
            if (y.Id == subject.Id || !IsConcluded(y.Status) || Judged(subject, y)) continue;
            var on = ConcludedOn(y);
            if (asked.Length > 0 && on.Length > 0 && string.CompareOrdinal(on, asked) < 0) continue;
            if (Link(fx, feats[y.Id], neighbors) is { } l)
                yield return new RipplePair(subject.Id, y.Id, l.Via, l.Feature, l.ViaFeature, Jp.Name(y.Status), on);
        }
    }

    /// <summary>台帳全体: 未決の協議ごとに、後から結論が出た協議（同じ機能のものだけ。解析なしでも計算できる範囲）。点検（<c>S_RELATED_DECISION</c>）が使う。</summary>
    public static List<RipplePair> ForOpen(LedgerSnapshot s)
    {
        var res = new List<RipplePair>();
        var feats = FeatureMap(s);
        var concluded = s.Discussions.Values.Where(q => IsConcluded(q.Status)).OrderBy(q => q.Id, StringComparer.Ordinal).ToList();
        foreach (var x in s.Discussions.Values.Where(q => IsOpen(q.Status)).OrderBy(q => q.Id, StringComparer.Ordinal))
            res.AddRange(PairsFor(feats, x, concluded, null));
        return res;
    }

    /// <summary>選んだ協議について: 未決なら「関連する決定」、結論済みなら「この決定の波及先」（未決の協議・アイテム）。</summary>
    public static (List<RipplePair> Pairs, List<RippleItem> Items) For(LedgerSnapshot s, string qId, IReadOnlyDictionary<string, IReadOnlySet<string>>? neighbors)
    {
        if (!s.Discussions.TryGetValue(qId, out var q)) return ([], []);
        var all = s.Discussions.Values.OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        var feats = FeatureMap(s);
        if (IsOpen(q.Status)) return (PairsFor(feats, q, all.Where(x => IsConcluded(x.Status)), neighbors).ToList(), []);
        if (!IsConcluded(q.Status)) return ([], []);
        var pairs = all.Where(x => IsOpen(x.Status)).SelectMany(x => PairsFor(feats, x, [q], neighbors)).ToList();
        var items = new List<RippleItem>();
        var fy = feats[q.Id];
        var alt = q.Decision?.Alternative;
        foreach (var c in s.ChangeRequests.Values.Where(c => c.Status is not (CrStatus.Done or CrStatus.Cancelled)).OrderBy(c => c.Id, StringComparer.Ordinal))
            foreach (var it in c.Items.Where(i => i.Status is ItemStatus.NotStarted or ItemStatus.Waiting or ItemStatus.Implemented or ItemStatus.Tested))
            {
                if (it.WaitingFor.Contains(q.Id) || (alt is not null && it.DecidedBy == alt) || it.Function is null) continue;
                if (Link(fy, [it.Function], neighbors) is { } l) items.Add(new RippleItem(it.Id, c.Id, l.Via, l.Feature, l.ViaFeature, Jp.Name(it.Status)));
            }
        return (pairs, items);
    }
}
