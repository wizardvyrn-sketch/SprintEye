using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Impact;

// 機能候補のまとめ方（spec 04 §4.2 手順 3、決定 0.35A、[仮案-37]）: 型ごとに分け、25 関数以上の型だけ入口の近さで分ける。
// 入口 = 解析が返した入口（XAML のイベント・main・周期処理・フレームワークの基底の上書き）と配線の規則に合う関数。
// 共有関数（呼び出し元 12 以上）は「共通」に外し、距離 3 まで。3 関数未満の枝は型の残りにまとめる。自動で作るのは下書きまで（確定は人）。

/// <summary>機能候補 1 件（確定前）。<see cref="Key"/> は候補の安定した名前（確定した機能の <c>origin.note</c> に残し、確定済みの判定に使う）。</summary>
public sealed record FeatureCandidate(string Key, string Type, string SuggestedName, bool Split, IReadOnlyList<AnalysisSymbol> Members,
    IReadOnlyList<(AnalysisSymbol Symbol, EntryKind Kind, Certainty Certainty)> Entries, IReadOnlyList<string> Files);

public static class FeatureCandidates
{
    public const int BigType = 25, MinBranch = 3, MaxDepth = 3, HubInDegree = 12;

    static string TypeShort(string typeId) => typeId.Split('.').Last();

    static IEnumerable<AnalysisSymbol> Universe(AnalysisGraph g) => g.Symbols.Where(s => s.Kind == "関数" && s.Synthetic is not true && s.Generated is not true);

    static EntryKind KindOf(string kind) => Jp.TryParse<EntryKind>(kind, out var k) ? k : EntryKind.Other;

    /// <summary>入口（解析の入口 + 配線の規則）。関数ごとに最初の種類 1 つ。</summary>
    public static Dictionary<string, (EntryKind Kind, Certainty Certainty)> EntriesOf(AnalysisGraph g)
    {
        var uni = Universe(g).ToDictionary(s => s.Symbol, StringComparer.Ordinal);
        var res = new Dictionary<string, (EntryKind, Certainty)>(StringComparer.Ordinal);
        foreach (var e in g.Entries.OrderBy(e => e.Symbol, StringComparer.Ordinal).ThenBy(e => e.Kind, StringComparer.Ordinal))
            if (uni.ContainsKey(e.Symbol) && !res.ContainsKey(e.Symbol)) res[e.Symbol] = (KindOf(e.Kind), e.Certainty == "推定" ? Certainty.Inferred : Certainty.Certain);
        foreach (var s in uni.Values)
            if (s.Wire is true && !res.ContainsKey(s.Symbol)) res[s.Symbol] = (EntryKind.Other, Certainty.Inferred);
        return res;
    }

    public static IReadOnlyList<FeatureCandidate> Propose(AnalysisGraph g)
    {
        var uni = Universe(g).OrderBy(s => s.Symbol, StringComparer.Ordinal).ToList();
        var byId = uni.ToDictionary(s => s.Symbol, StringComparer.Ordinal);
        var entries = EntriesOf(g);

        // ---- 入口から呼び出しの向きにたどる（共有関数は入れず、距離 3 まで）----
        var outEdges = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var callers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var c in g.Calls)
        {
            if (!byId.ContainsKey(c.From) || !byId.ContainsKey(c.To)) continue;
            (outEdges.TryGetValue(c.From, out var o) ? o : outEdges[c.From] = new(StringComparer.Ordinal)).Add(c.To);
            (callers.TryGetValue(c.To, out var cs) ? cs : callers[c.To] = new(StringComparer.Ordinal)).Add(c.From);
        }
        bool Hub(string s) => callers.TryGetValue(s, out var cs) && cs.Count >= HubInDegree;
        var label = new Dictionary<string, string>(StringComparer.Ordinal);   // 関数 → それに届く入口
        var frontier = new List<string>();
        foreach (var e in entries.Keys.OrderBy(x => x, StringComparer.Ordinal)) { label[e] = e; frontier.Add(e); }
        for (var d = 0; d < MaxDepth && frontier.Count > 0; d++)
        {
            var next = new List<string>();
            foreach (var f in frontier)
                if (outEdges.TryGetValue(f, out var ns))
                    foreach (var n in ns)
                        if (!label.ContainsKey(n) && !Hub(n)) { label[n] = label[f]; next.Add(n); }
            frontier = next;
        }

        var result = new List<FeatureCandidate>();
        foreach (var grp in uni.Where(s => s.Container is not null).GroupBy(s => s.Container!, StringComparer.Ordinal).OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var members = grp.ToList();
            if (members.Count < BigType) { result.Add(Make(grp.Key, grp.Key, false, members, entries, byId, TypeShort(grp.Key))); continue; }
            // 大きい型: 届く入口ごとに分ける。届かない関数は「その他」、共有関数は「共通」。小さすぎる枝は「その他」にまとめ直す
            var sub = new Dictionary<string, List<AnalysisSymbol>>(StringComparer.Ordinal);
            foreach (var m in members)
            {
                var k = label.TryGetValue(m.Symbol, out var ent) ? "e:" + ent : Hub(m.Symbol) ? "common" : "rest";
                (sub.TryGetValue(k, out var l) ? l : sub[k] = []).Add(m);
            }
            foreach (var k in sub.Keys.Where(k => k != "rest" && k != "common" && sub[k].Count < MinBranch).ToList())
            {
                (sub.TryGetValue("rest", out var r) ? r : sub["rest"] = []).AddRange(sub[k]);
                sub.Remove(k);
            }
            foreach (var (k, list) in sub.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                var name = k.StartsWith("e:") ? $"{TypeShort(grp.Key)}: {ImpactEngine.ShortName(k[2..]).Split('.').Last()}" : k == "common" ? $"{TypeShort(grp.Key)}（共通）" : $"{TypeShort(grp.Key)}（その他）";
                result.Add(Make(grp.Key, $"{grp.Key}#{(k.StartsWith("e:") ? k[2..] : k)}", true, list, entries, byId, name, k.StartsWith("e:") ? k[2..] : null));
            }
        }
        return [.. result.OrderByDescending(c => c.Members.Count).ThenBy(c => c.Key, StringComparer.Ordinal)];
    }

    static FeatureCandidate Make(string type, string key, bool split, List<AnalysisSymbol> members, Dictionary<string, (EntryKind Kind, Certainty Certainty)> entries,
        Dictionary<string, AnalysisSymbol> byId, string name, string? labelEntry = null)
    {
        var es = members.Where(m => entries.ContainsKey(m.Symbol)).Select(m => (m, entries[m.Symbol].Kind, entries[m.Symbol].Certainty)).ToList();
        // 分けた候補は、その枝に届く入口（他の型にあってもよい）を入口にする
        if (labelEntry is not null && byId.TryGetValue(labelEntry, out var le) && es.All(x => x.m.Symbol != labelEntry)) es.Insert(0, (le, entries[labelEntry].Kind, entries[labelEntry].Certainty));
        return new FeatureCandidate(key, type, name, split, members, es, [.. members.Select(m => m.File).Distinct().OrderBy(x => x, StringComparer.Ordinal)]);
    }

    /// <summary>範囲の指定 1 件が当たる関数か。型 = Container、ファイル = File、フォルダ（種類「その他」・記号なし・末尾 /）= 前方一致、それ以外 = 記号。</summary>
    public static bool AnchorHits(Anchor a, AnalysisSymbol s) => a.Kind switch
    {
        AnchorKind.Type => s.Container == a.Symbol,
        AnchorKind.File => s.File == a.File,
        // フォルダ = 「その他」で記号が無く、末尾が「/」（取り込みの files の形。spec 04 §4.7）。配下の全部
        AnchorKind.Other when a.Symbol is null && a.File.EndsWith('/') => s.File.StartsWith(a.File, StringComparison.Ordinal),
        _ => s.Symbol == a.Symbol,
    };

    /// <summary>解析の対象になる関数（生成・合成を除く）。</summary>
    public static IReadOnlyList<AnalysisSymbol> Functions(AnalysisGraph g) => Universe(g).ToList();

    /// <summary>確定した機能が指す関数（起点に使う）: 入口 + 含める型・関数・ファイル・フォルダの関数 − 外すもの。</summary>
    public static IReadOnlyList<string> Resolve(Feature f, AnalysisGraph g)
    {
        var uni = Universe(g).ToList();
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in f.Scope?.Entries ?? []) if (e.Anchor.Symbol is { } sym && uni.Any(s => s.Symbol == sym)) set.Add(sym);
        foreach (var a in f.Scope?.Include ?? []) foreach (var s in uni.Where(s => AnchorHits(a, s))) set.Add(s.Symbol);
        foreach (var a in f.Scope?.Exclude ?? []) foreach (var s in uni.Where(s => AnchorHits(a, s))) set.Remove(s.Symbol);
        return [.. set.OrderBy(x => x, StringComparer.Ordinal)];
    }
}
