using System.Text.RegularExpressions;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;

namespace TraceLoop.Core.Impact;

/// <summary>起点の語ごとの合い具合（選ぶたびに候補の件数を出す）と、依頼文からの機械の提案（spec 04 §4.3 [仮案-40]）。提案は自動で起点に入れない（採用は人）。</summary>
public static partial class StartAdvisor
{
    /// <summary>1 つの語に合う関数が多すぎて絞れない目安（R-13 の規則と同じ 25 件）。</summary>
    public const int TooBroad = 25;
    /// <summary>起点の件数の目安（3〜8 件）と、警告にする件数（13 件以上）。</summary>
    public const int RecommendedMax = 8, WarnAt = 13;
    public const int MaxWords = 12;

    public sealed record WordHit(string Word, int NameHits, int BodyHits, int Total, IReadOnlyList<string> Samples);

    static readonly HashSet<string> Stop = new(StringComparer.OrdinalIgnoreCase)
    {
        "feat", "fix", "docs", "build", "test", "chore", "refactor", "the", "and", "for", "with", "from", "into", "that", "this", "not", "are",
        "local", "cloud", "app", "core", "cli", "doc", "dev", "poc", "ci",
    };

    static IEnumerable<AnalysisSymbol> Universe(AnalysisGraph g) => g.Symbols.Where(s => s.Kind == "関数" && s.Synthetic is not true && s.Generated is not true);

    /// <summary>語に合う関数（名前: 型名.関数名に含む、本文: 解析の terms に含む）。</summary>
    public static WordHit Hits(AnalysisGraph g, string word)
    {
        var lw = word.ToLowerInvariant();
        int name = 0, body = 0;
        var samples = new List<string>();
        foreach (var s in Universe(g).OrderBy(x => x.Symbol, StringComparer.Ordinal))
        {
            var sn = ImpactEngine.ShortName(s.Symbol);
            var n = sn.Contains(word, StringComparison.OrdinalIgnoreCase);
            var b = s.Terms?.Contains(lw, StringComparison.Ordinal) ?? false;
            if (n) name++;
            if (b && !n) body++;
            if ((n || b) && samples.Count < 3) samples.Add(sn);
        }
        return new WordHit(word, name, body, name + body, samples);
    }

    /// <summary>
    /// 広すぎる語の代わりに使える語（0.91A [仮案-81]）: その語に合う関数を持つ型の名前のうち、型の名前だけで 1〜25 件に収まるもの。最大 4 つ、
    /// 名前に語を含む型を先に、合う関数の多い順（同数は名前の順）。広すぎない語・合う型が無い語では空。機械の提案で、起点には入れない。
    /// 0.91B: テストのプロジェクトの型は挙げない（順位付けと同じ判定 [仮案-78]。テストは型も関数も多く、4 つとも埋まっていた）。語がテストの関数にしか合わないときだけ、テストの型を挙げる。
    /// 件数は、足した後に出る件数と同じ数え方（テストの関数も含む）のまま。
    /// </summary>
    public static IReadOnlyList<WordHit> Narrower(AnalysisGraph g, WordHit broad)
    {
        if (broad.Total <= TooBroad) return [];
        var lw = broad.Word.ToLowerInvariant();
        var all = Universe(g).ToList();
        var tests = ImpactEngine.TestProjects(all);
        var hits = all.Select(s => (S: s, Name: ImpactEngine.ShortName(s.Symbol))).Where(x => x.Name.IndexOf('.') > 0
            && (x.Name.Contains(broad.Word, StringComparison.OrdinalIgnoreCase) || (x.S.Terms?.Contains(lw, StringComparison.Ordinal) ?? false))).ToList();
        var product = hits.Where(x => !tests.Contains(x.S.Project ?? "")).ToList();
        var types = (product.Count > 0 ? product : hits).GroupBy(x => x.Name[..x.Name.IndexOf('.')], StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.Count(), StringComparer.Ordinal);
        // 語としても収まるかを数え直す（型の名前が、ほかの型の名前や本文にも出ることがある）。数え直しは多くて 40 型
        return [.. types.Where(p => !p.Key.Equals(broad.Word, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.Key.Contains(broad.Word, StringComparison.OrdinalIgnoreCase)).ThenByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)
            .Take(40).Select(p => Hits(g, p.Key)).Where(h => h.Total is >= 1 and <= TooBroad).Take(4)];
    }

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9]{2,}|[一-鿿゠-ヿー]{2,}")]
    private static partial Regex WordRx();

    /// <summary>依頼文から起点の語を提案する。語 = 英数字 3 文字以上・漢字/カタカナ 2 文字以上。合う関数が 1〜25 件の語を、合う件数の少ない順に最大 12 語。
    /// 合わなかった語・広すぎた語の件数も返す（なぜ提案が少ないかの説明に使う）。</summary>
    public static (IReadOnlyList<WordHit> Proposed, int Candidates, int NoMatch, int TooBroadCount) Propose(AnalysisGraph g, string text)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var words = WordRx().Matches(text).Select(m => m.Value).Where(w => !Stop.Contains(w) && seen.Add(w)).ToList();
        var hits = words.Select(w => Hits(g, w)).ToList();
        var ok = hits.Where(h => h.Total >= 1 && h.Total <= TooBroad).OrderBy(h => h.Total).ThenBy(h => h.Word, StringComparer.Ordinal).Take(MaxWords).ToList();
        return (ok, words.Count, hits.Count(h => h.Total == 0), hits.Count(h => h.Total > TooBroad));
    }
}
