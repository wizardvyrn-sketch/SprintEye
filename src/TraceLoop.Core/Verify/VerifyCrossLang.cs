using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

/// <summary>言語の境目の推定の結び付き 1 本: 相手の部品と、両方にある約束の文字列。</summary>
public sealed record CrossLink(VUnit Other, IReadOnlyList<string> Literals);

/// <summary>
/// 0.85A（spec 04 §4.9 [仮案-73]）: 言語・プロセスの境目の推定の結び付き。利用者の決定（2026-12-20、推奨どおり）: C# 以外は、
/// <b>関数の切れ目と文字列の定数だけ</b>を読む軽い読み方を、推定として先に入れる（本格的な解析は後）。いまは Java と Kotlin。
/// <list type="bullet">
/// <item>関数: Java のメソッドの宣言・Kotlin の <c>fun</c> の行から、波括弧の対応で終わりまで（文字列・注釈の中の括弧は数えない）。</item>
/// <item>約束の文字列: 識別子の形（英字で始まり英数字と下線、2〜40 文字）の文字列の定数。JSON のキー・操作の名前に当たる。</item>
/// <item>結ぶ: C# の部品と他の言語の部品が、約束の文字列を 2 つ以上共有し、そのうち 1 つ以上が全体で 4 部品以下にしかない（ありふれた "id"・"ok" だけでは結ばない）。</item>
/// </list>
/// 照合の辺（<see cref="VerifyModel.Edges"/>）には入れない（流すシナリオは変えない）。指摘「言語の境目の見直し」に出すだけ。
/// 題材: StateScope の Android 対応で、C# が送る <c>"id": null</c> を Java の橋渡しが文字 "null" と読み、name: の要素が 40/40 見つからなかった。
/// </summary>
public static partial class VerifyEngine
{
    public const string CrossLangKind = "言語の境目の見直し";

    [GeneratedRegex(@"^\s*(?:@\w+(?:\([^)]*\))?\s+)*(?:(?:public|private|protected|static|final|synchronized|abstract|native|default)\s+)*(?:<[^>]+>\s+)?[\w.<>\[\],? ]+?\s+(\w+)\s*\([^;{]*\)\s*(?:throws\s+[\w.,\s]+)?\{?\s*$")] private static partial Regex JavaMethod();
    [GeneratedRegex(@"^\s*(?:(?:public|private|protected|internal|override|suspend|inline|open|abstract|private)\s+)*fun\s+(?:<[^>]+>\s*)?(?:[\w.]+\.)?(\w+)\s*\(")] private static partial Regex KotlinFun();
    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")] private static partial Regex AnyString();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{1,39}$")] private static partial Regex ProtocolWord();

    static readonly HashSet<string> JavaKeywords = new(StringComparer.Ordinal) { "if", "for", "while", "switch", "catch", "synchronized", "return", "new", "else", "try", "do" };

    /// <summary>Java・Kotlin のファイルの関数（種類 java / kt）。ファイルは root からの相対。</summary>
    public static List<VUnit> OtherLanguageUnits(IReadOnlyDictionary<string, string[]> lines)
    {
        var res = new List<VUnit>();
        foreach (var (file, text) in lines.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            bool java = file.EndsWith(".java", StringComparison.Ordinal), kt = file.EndsWith(".kt", StringComparison.Ordinal);
            if (!java && !kt) continue;
            string cls = Path.GetFileNameWithoutExtension(file);
            for (var i = 1; i <= text.Length; i++)
            {
                var l = text[i - 1];
                var m = java ? JavaMethod().Match(l) : KotlinFun().Match(l);
                if (!m.Success || (java && (JavaKeywords.Contains(m.Groups[1].Value) || l.TrimStart().StartsWith("return ", StringComparison.Ordinal)))) continue;
                var end = BlockEnd(text, i);
                if (end is null) continue;
                res.Add(new VUnit(file, $"{cls}.{m.Groups[1].Value}", i, end.Value, java ? "java" : "kt"));
                i = end.Value;   // 入れ子の関数（無名クラスの中など）は外側の関数に含める
            }
        }
        return res;
    }

    /// <summary>宣言の行から、最初の <c>{</c> に対応する <c>}</c> の行。式だけの Kotlin の関数（<c>= …</c>）はその行。見つからなければ null。</summary>
    static int? BlockEnd(string[] text, int start)
    {
        int depth = 0; bool opened = false;
        for (var i = start; i <= text.Length && i < start + 2000; i++)
        {
            var l = AnyString().Replace(text[i - 1], "\"\"");
            var c = l.IndexOf("//", StringComparison.Ordinal);
            if (c >= 0) l = l[..c];
            if (!opened && i == start && !l.Contains('{') && l.Contains('=')) return start;
            foreach (var ch in l)
            {
                if (ch == '{') { depth++; opened = true; }
                else if (ch == '}' && opened && --depth == 0) return i;
            }
            if (!opened && i > start + 3) return null;
        }
        return null;
    }

    /// <summary>部品の本文の約束の文字列（識別子の形の文字列の定数）。注釈の後ろは数えない。</summary>
    static HashSet<string> ProtocolLiterals(VUnit u, IReadOnlyDictionary<string, string[]> lines)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (!lines.TryGetValue(u.File, out var text)) return set;
        for (var i = Math.Max(1, u.Start); i <= Math.Min(text.Length, u.End); i++)
            foreach (Match m in AnyString().Matches(text[i - 1]))
                if (ProtocolWord().IsMatch(m.Groups[1].Value)) set.Add(m.Groups[1].Value);
        return set;
    }

    /// <summary>C# の部品と他の言語の部品の推定の結び付き（両向き）。</summary>
    public static Dictionary<VUnit, List<CrossLink>> CrossLanguageLinks(IReadOnlyList<VUnit> csUnits, IReadOnlyList<VUnit> others, IReadOnlyDictionary<string, string[]> lines)
    {
        var res = new Dictionary<VUnit, List<CrossLink>>();
        if (others.Count == 0) return res;
        var lit = csUnits.Where(u => u.Kind == "cs").Concat(others).ToDictionary(u => u, u => ProtocolLiterals(u, lines));
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in lit.Values) foreach (var w in s) df[w] = df.GetValueOrDefault(w) + 1;
        foreach (var o in others)
        {
            if (lit[o].Count < 2) continue;
            foreach (var c in csUnits.Where(u => u.Kind == "cs"))
            {
                var shared = lit[c].Intersect(lit[o]).Order(StringComparer.Ordinal).ToList();
                if (shared.Count < 2 || shared.Min(w => df[w]) > 4) continue;
                (res.TryGetValue(c, out var a) ? a : res[c] = []).Add(new CrossLink(o, shared));
                (res.TryGetValue(o, out var b) ? b : res[o] = []).Add(new CrossLink(c, shared));
            }
        }
        return res;
    }

    /// <summary>変えた部品（C# と他の言語）の、言語の境目の向こう側の部品。無ければ null。</summary>
    public static VerifyFinding? CrossLangFinding(VerifyModel m, IEnumerable<VUnit> changed)
    {
        var ch = changed.Where(u => !m.Tests.Side.Contains(u)).ToHashSet();
        bool Keep(CrossLink l) => !m.Tests.Side.Contains(l.Other);   // テストの側（約束を試すテスト）は向こう側に数えない
        var items = new List<string>();
        foreach (var u in ch.OrderBy(u => u.Kind == "cs" ? 0 : 1).ThenBy(u => u.Id, StringComparer.Ordinal))   // C# の変更から先に
            if (m.CrossLinks.TryGetValue(u, out var ls))
                foreach (var l in ls.Where(l => Keep(l) && !ch.Contains(l.Other)))
                    items.Add($"{u.Name} ↔ {l.Other.File}|{l.Other.Name}（文字列 {string.Join("・", l.Literals.Take(5).Select(w => $"\"{w}\""))}{(l.Literals.Count > 5 ? " ほか" : "")}）");
        // 両側を一緒に変えた組も、見直しの対象として挙げる（片側だけの直しの見落としを防ぐのではなく、両側の約束が合っているかを見る）
        foreach (var u in ch.Where(u => u.Kind != "cs").OrderBy(u => u.Id, StringComparer.Ordinal))
            if (m.CrossLinks.TryGetValue(u, out var ls))
                foreach (var l in ls.Where(l => Keep(l) && ch.Contains(l.Other)))
                    items.Add($"{l.Other.Name} ↔ {u.File}|{u.Name}（両側を変えた。文字列 {string.Join("・", l.Literals.Take(5).Select(w => $"\"{w}\""))}）");
        if (items.Count == 0) return null;
        var list = items.Distinct(StringComparer.Ordinal).ToList();
        return new VerifyFinding(CrossLangKind, null, null,
            $"約束の文字列を共有する言語の境目の向こう側を見直す（推定）: {string.Join("; ", list.Take(6))}{(list.Count > 6 ? $" ほか {list.Count - 6}" : "")}");
    }

    /// <summary>行に当たる部品（C# / TypeScript と、他の言語の関数）。</summary>
    public static VUnit? AnyUnitAt(VerifyModel m, string file, int line) =>
        UnitAt(m.Units, m.Lines, file, line) ?? m.OtherUnits.FirstOrDefault(u => u.File == file && u.Start <= line && line <= u.End);
}
