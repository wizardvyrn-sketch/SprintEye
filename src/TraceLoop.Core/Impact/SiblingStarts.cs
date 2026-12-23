using System.Text.RegularExpressions;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;

namespace TraceLoop.Core.Impact;

/// <summary>種類の起点の 1 語の結果: 合う関数（記号）と、文字列の定数で合った数・欄（名前）で合った数。</summary>
public sealed record SiblingHit(string Word, IReadOnlyList<string> Symbols, int ByLiteral, int ByMember);

/// <summary>
/// 0.84A（spec 04 §4.3 [仮案-72]）: 種類の追加の起点（<c>trace impact --sibling reload</c>）。
/// 既存の種類（例 goto・reload）と並べて新しい種類（例 back）を足す変更では、既存の種類を扱う場所に足し忘れが出る（StateScope 1.63A〜1.63B の back）。
/// 語の起点（<c>-k</c>）は名前・本文の語に合うので、同じ名前の別物（画面の読み直しの <c>AppState.Reload</c>）が上位に混ざる。
/// ここでは関数の本文を読み、既存の種類を<b>値として扱う形</b>だけを数える:
/// <list type="bullet">
/// <item>文字列の定数がその語と等しい（<c>"reload"</c>。大小は問わない）</item>
/// <item>その語の名前（大小は問わない）を、呼び出しでなく欄・値として使う（<c>a.Reload</c>・<c>Reload = …</c>・<c>if (Reload)</c>。後ろに <c>(</c> が続くものは呼び出しなので数えない）</item>
/// </list>
/// 関数の名前そのもの・注釈（<c>//</c> の後ろ）は数えない。ソースを読めなければ例外（黙って語の起点に替えない）。
/// </summary>
public static class SiblingStarts
{
    public static List<SiblingHit> Find(AnalysisGraph g, string rootDir, IReadOnlyList<string> words)
    {
        var funcs = g.Symbols.Where(s => s.Kind == "関数" && s.Synthetic is not true && s.Generated is not true && s.Lines is { Length: >= 2 }).ToList();
        var files = new Dictionary<string, string[]?>(StringComparer.Ordinal);
        string[]? Text(string rel)
        {
            if (files.TryGetValue(rel, out var t)) return t;
            var p = Path.Combine(rootDir, rel);
            return files[rel] = File.Exists(p) ? File.ReadAllLines(p) : null;
        }
        var res = new List<SiblingHit>();
        foreach (var w in words)
        {
            var lit = new Regex("\"" + Regex.Escape(w) + "\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            // 欄・値としての名前: 前が英数字・下線・引用符でなく、後ろに ( が続かない
            var member = new Regex(@"(?<![\w""])" + Regex.Escape(w) + @"(?![\w""])(?!\s*(<[^>]*>)?\s*\()", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var syms = new List<string>();
            int byLit = 0, byMember = 0;
            foreach (var s in funcs)
            {
                var text = Text(s.File);
                if (text is null) continue;
                bool l = false, m = false;
                for (var i = Math.Max(1, s.Lines![0]); i <= Math.Min(text.Length, s.Lines[1]) && !(l && m); i++)
                {
                    var line = StripComment(text[i - 1]);
                    if (!l && lit.IsMatch(line)) l = true;
                    if (!m && member.IsMatch(StripStrings(line))) m = true;
                }
                if (!l && !m) continue;
                syms.Add(s.Symbol);
                if (l) byLit++;
                if (m) byMember++;
            }
            res.Add(new SiblingHit(w, syms.Order(StringComparer.Ordinal).ToList(), byLit, byMember));
        }
        if (files.Count > 0 && files.Values.All(t => t is null))
            throw new IOException($"ソースを読めません（{rootDir}）。--sibling は関数の本文を読むので、台帳の root の場所か --repo を確かめてください");
        return res;
    }

    /// <summary>行の注釈（文字列の外の <c>//</c> の後ろ）を除く。</summary>
    static string StripComment(string line)
    {
        bool inStr = false;
        for (var i = 0; i < line.Length - 1; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\')) inStr = !inStr;
            else if (!inStr && line[i] == '/' && line[i + 1] == '/') return line[..i];
        }
        return line;
    }

    /// <summary>文字列の定数の中身を空にする（名前の一致を文字列の中で数えない）。</summary>
    static string StripStrings(string line) => Regex.Replace(line, "\"(?:[^\"\\\\]|\\\\.)*\"", "\"\"");
}
