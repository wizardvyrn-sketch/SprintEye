namespace TraceLoop.Core.Verify;

/// <summary>
/// 0.90A [仮案-80]: 照合で判断できない変更。「流すシナリオが無い」（確かめなくてよい）と「読めない・結び付けられないので分からない」を分ける。
/// 分からない変更があれば指摘 <see cref="UndecidedKind"/> と理由を出し、全シナリオ（定義で skip のものを除く）を <see cref="VerifyAssessment.Fallback"/> に入れる。
/// 絞った結果（Plan）は変えない。文書・設定・試験のファイルと、画面やサーバーのフォルダの外の道具では出さない（変更のたびに全部流す案内になるため）。
/// </summary>
public static partial class VerifyEngine
{
    public const string UndecidedKind = "判断できない";

    /// <summary>ふるまいを変えるプログラムのファイル。ここに無いもの（.css・.json・.md・画像など）は、今までどおり「照合の外」として名前だけを出す。</summary>
    static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".xaml", ".ts", ".tsx", ".html", ".js", ".mjs", ".cjs", ".jsx", ".vue", ".svelte", ".py", ".java", ".kt", ".rs", ".go",
        ".c", ".h", ".cpp", ".cc", ".cxx", ".hpp", ".hh", ".vb", ".fs", ".rb", ".php", ".swift", ".dart",
    };

    static bool IsCodeFile(string file) => CodeExtensions.Contains(Path.GetExtension(file)) && !file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);

    /// <summary>試験のファイル（tests フォルダ・X.Tests のプロジェクト・test_x.py・x_test.go・x.test.ts・x.spec.js・XTests.cs）。変えても、動かすプログラムは変わらない。</summary>
    static bool IsTestFile(string file)
    {
        var parts = file.Split('/');
        if (parts[..^1].Any(p => p.Equals("test", StringComparison.OrdinalIgnoreCase) || p.Equals("tests", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".Test", StringComparison.OrdinalIgnoreCase))) return true;
        var name = Path.GetFileNameWithoutExtension(parts[^1]);
        return name.StartsWith("test_", StringComparison.Ordinal) || name.EndsWith("_test", StringComparison.Ordinal) || name.EndsWith(".test", StringComparison.Ordinal)
            || name.EndsWith(".spec", StringComparison.Ordinal) || name.EndsWith("Tests", StringComparison.Ordinal);
    }

    /// <summary>プログラムを動かす端末なのに、そのソースのフォルダが分からないもの（C# のプロジェクトでない起動など）。写し（like）と、読むだけのデータ源は数えない。</summary>
    static List<string> UnlocatedTerminals(System.Text.Json.Nodes.JsonNode index, Dictionary<string, string?> tdirs) =>
        [.. Arr(index["terminals"]).Where(t => Sn(t["like"]) is null && tdirs.GetValueOrDefault(S(t["name"])) is null
            && (t["launch"] is not null || S(t["adapter"]) is "uia" or "web" or "android" or "atspi")).Select(t => S(t["name"])).Order(StringComparer.Ordinal)];

    /// <summary>動かすプログラムの一部でありうるファイルか。フォルダの分からない端末があれば、どのファイルもありうる。</summary>
    static bool MayRun(VerifyModel m, string file) =>
        m.UnlocatedTerminals.Count > 0 || m.TerminalDirs.Any(d => file.StartsWith(d + "/", StringComparison.Ordinal))
        || (Path.GetExtension(file) is ".cs" or ".xaml" && m.Units.Any(u => u.Kind.StartsWith("cs", StringComparison.Ordinal) && file.StartsWith(u.Dir + "/", StringComparison.Ordinal)));

    /// <summary>判断できない理由（無ければ空）。</summary>
    /// <param name="changed">変えた部品。</param>
    /// <param name="otherChanged">変えた、照合の辺に入れていない言語（Java・Kotlin）の関数。</param>
    /// <param name="linked">変更が、確認点かシナリオのどれかに結び付いた。</param>
    static List<string> UndecidedReasons(VerifyModel m, VerifyChange ch, IReadOnlyCollection<VUnit> changed, IReadOnlyCollection<VUnit> otherChanged, bool linked)
    {
        var reasons = new List<string>();
        static string Names(IEnumerable<string> xs) { var l = xs.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(); return string.Join(", ", l.Take(6)) + (l.Count > 6 ? $" ほか {l.Count - 6}" : ""); }

        // 1. 名前で指した部品が無い（名前の誤り・名前が変わった・解析していない言語）
        var known = m.Units.Concat(m.OtherUnits).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
        bool Fuzzy(string id) => ch.Fuzzy && id.IndexOf('|') is > 0 and var i && changed.Any(u => u.File == id[..i]
            && (Last(u) == id[(i + 1)..] || (u.Name.EndsWith(".#ctor", StringComparison.Ordinal) && u.Name.Split('.')[0] == id[(i + 1)..])));
        var missing = ch.Units.Where(id => !known.Contains(id) && !Fuzzy(id)).ToList();
        if (missing.Count > 0) reasons.Add($"変えた部品が、解析の結果に見つからない: {Names(missing)}");

        // 2. 変えたファイルを読んでいない・部品に分けられない
        var version = (ch.VersionOnly ?? []).ToHashSet(StringComparer.Ordinal);
        var at = (ch.Lines ?? []).Concat((ch.Removed ?? []).Select(r => r.At)).Select(ParseAt).Where(x => x is not null).Select(x => x!.Value).Where(x => !version.Contains(x.File)).ToList();
        var withUnits = m.Units.Concat(m.OtherUnits).Select(u => u.File).ToHashSet(StringComparer.Ordinal);
        var unread = at.Select(x => x.File).Concat(ch.Files ?? []).Distinct(StringComparer.Ordinal)
            .Where(f => !withUnits.Contains(f) && !(f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && (m.Lines.ContainsKey(f) || m.FunctionlessCs.Contains(f)))   // 関数の無い C#（記録の型・列挙型だけ）は 3 で見る
                && IsCodeFile(f) && !IsTestFile(f) && MayRun(m, f)).ToList();
        if (unread.Count > 0) reasons.Add($"変えたファイルを部品に分けて読めない（未対応の言語か、解析の後にできたファイル）: {Names(unread)}");

        // 3. 読んだファイルの行だが、どの部品にも当たらず、ほかに変えた部品も無い（列挙型だけの変更など）
        if (changed.Count == 0 && otherChanged.Count == 0)
        {
            var loose = at.Where(x => !unread.Contains(x.File) && !IsTestFile(x.File) && (m.FunctionlessCs.Contains(x.File) || m.Lines.TryGetValue(x.File, out var tx) && UnitAt(m.Units, m.Lines, x.File, x.Line) is null
                && !(x.Line >= 1 && x.Line <= tx.Length && (Neutral(tx[x.Line - 1]) || CsHeader(tx[x.Line - 1]))))).Select(x => $"{x.File}:{x.Line}").ToList();
            if (loose.Count > 0) reasons.Add($"変えた行が、どの部品にも当たらない: {Names(loose)}");
        }

        // 4. 部品は分かったが、端末のソースの場所が分からず、画面の要素やシナリオと結び付けられない
        if (changed.Count > 0 && !linked && m.UnlocatedTerminals.Count > 0)
            reasons.Add($"端末 {Names(m.UnlocatedTerminals)} のソースの場所が分からず、変えた部品をシナリオに結び付けられない");

        // 5. 照合の辺に入れていない言語の関数（推定の見直し先は別の指摘「言語の境目の見直し」）
        if (otherChanged.Count > 0) reasons.Add($"Java・Kotlin の関数は、どのシナリオが動かすかを追えない: {Names(VerifyLoader.UnitNames([.. otherChanged.Select(u => u.Id)]))}");
        return reasons;
    }
}
