using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;

namespace TraceLoop.Core.Verify;

// FN-14（spec 04 §4.9、[仮案-53]）: 動作確認の充分性。StateScope の定義の索引（statescope-index/1）と実行の記録を、
// 対象のソース（読むだけ）と解析結果（記号・呼び出し・入口）に照らし、変更ごとに「流すシナリオ」と「足りない確認」を出す。
// 規則は試作 prototype/statescope-link/vertical.py（検討 §10）をそのまま移したもの（0.66A、docs/review/fn14-product-design-2026-12-13.md）。
// すべて純粋関数（ファイルを読むのは呼び出し側）。同じ入力なら同じ出力（並びも）。値（画面の文言・入力）は扱わない。

/// <summary>部品: 関数（cs）・最上位の文の区切り（cs-top）・HTML の中の JS の関数（js）と最上位（js-top）。Id は「ファイル|名前」。</summary>
public sealed class VUnit(string file, string name, int start, int end, string kind, string? dir = null)
{
    public string File { get; } = file;
    public string Name { get; } = name;
    public int Start { get; } = start;
    public int End { get; } = end;
    public string Kind { get; } = kind;
    public string Id => File + "|" + Name;
    /// <summary>
    /// 端末に結ぶためのフォルダ: そのファイルを含む一番深いプロジェクト（csproj）のフォルダ。プロジェクトが無ければ root からの相対の最初の区切り。
    /// 0.68A（改善のサイクル）: root の直下 1 段のプロジェクト（サンプル）だけでなく、src/&lt;プロジェクト&gt;/ の形（StateScope 自身）でも結べるように。
    /// </summary>
    public string Dir { get; } = dir ?? file.Split('/')[0];
    public bool IsJs => Kind.StartsWith("js", StringComparison.Ordinal);
    /// <summary>0.79A: TypeScript / TSX の部品（ts・ts-in・ts-top）。</summary>
    public bool IsTs => Kind.StartsWith("ts", StringComparison.Ordinal);
    public override string ToString() => Id;
}

/// <summary>対象のソース（読むだけ）: root からの相対のパス（'/' 区切り）→ 行。.cs（記号のあるもの）と .html。csproj は AssemblyName の対応に使う。</summary>
/// <param name="FunctionlessCs">0.90A: プロジェクトの中の、解析の記号が無く、関数も書いていない C# のファイル（定数・記録の型だけ）。解析の後にできたファイルと分ける。</param>
public sealed record VerifySource(IReadOnlyDictionary<string, string[]> Files, IReadOnlyDictionary<string, string> CsprojTexts, IReadOnlySet<string>? FunctionlessCs = null);

/// <summary>確認点（状態・操作・禁止・出来事・ダイアログの扱い・制約・一致）。Units は結び付いた部品と根拠。</summary>
public sealed class VPoint(string key, string kind, string terminal)
{
    public string Key { get; } = key;
    public string Kind { get; } = kind;
    public string Terminal { get; } = terminal;
    public Dictionary<VUnit, string> Units { get; } = new();
    public bool Always { get; init; }
    public JsonNode? Constraint { get; init; }
    public JsonNode? Agreement { get; init; }
}

/// <summary>シナリオの見方: 起動する端末、実行する部品（静的）、見る確認点。</summary>
/// <param name="Skip">定義で <c>skip: true</c>（通常の実行では流さない。探索のシナリオなど）。流すシナリオには入れず、手で流す候補として別に出す（0.67A）。</param>
/// <param name="Features">0.69A: シナリオが使う道具の機能（giveUpAfter・fault・probe・sync・onlyIn・explore）。道具の変更を行で絞るのに使う。</param>
public sealed record VScenario(string Id, IReadOnlyList<string> Launched, HashSet<VUnit> Runs, HashSet<string> Observed, bool Explore, bool Skip = false,
    IReadOnlySet<string>? Features = null);

/// <summary>実行の記録の要約（シナリオの最新の実行）。値は持たない。</summary>
public sealed record RunSummary(string Run, string Verdict, string Start, HashSet<string> Visited, bool StatesKnown, IReadOnlyList<RunRecord>? History = null);

/// <summary>0.87A: シナリオの 1 回の実行（記録のフォルダ名・判定・始まり）。揺れの判定に使う。</summary>
public sealed record RunRecord(string Run, string Verdict, string Start);

/// <summary>変更: 部品の ID か、ファイルと行（"file:line"）。Fuzzy は「ファイル|関数名」を型.関数名に当てる（履歴から）。At は変更の日（古いの判定）。</summary>
/// <param name="Removed">0.70A: 消した行（差分の <c>-</c> の行）の文字列と、それがあった場所（今の版の "file:line"）。道具の変更を機能で絞るのにだけ使う（出力・ログには出さない）。</param>
/// <param name="Files">0.90A: 行で表せない変更のファイル（消したファイル）。判断できない変更かどうかだけに使う。</param>
/// <param name="VersionOnly">0.90A: 版番号の更新だけのファイル（差分から）。判断できない変更に数えない。</param>
public sealed record VerifyChange(string Key, string Title, IReadOnlyList<string> Units, IReadOnlyList<string>? Lines = null, string? At = null, bool Fuzzy = false,
    IReadOnlyList<VerifyRemovedLine>? Removed = null, IReadOnlyList<string>? Files = null,
    IReadOnlyList<string>? VersionOnly = null);

/// <summary>消した行: 今の版での場所（"file:line"）と、消した文字列。</summary>
/// <param name="Paired">変えた行（書き換え）: At の行の前の姿。false は消しただけの行（At はその前後の行。それだけで 1 つの変更として数える）。</param>
public sealed record VerifyRemovedLine(string At, string Text, bool Paired = false);

public sealed record VerifyFinding(string Kind, string? Point, string? Scenario, string Detail);

/// <param name="Fallback">0.90A: 判断できない変更があるとき、代わりに流す全シナリオ（定義で skip のものを除く）。無ければ null。</param>
public sealed record VerifyAssessment(string Key, string Title, IReadOnlyList<string> Units, int AffectedUnits, IReadOnlyList<string> AffectedPoints,
    IReadOnlyList<string> DirectPoints, IReadOnlyList<string> Plan, IReadOnlyList<string> MinCover, IReadOnlyList<string> RunsButNotObserve,
    IReadOnlyList<string> Excess, IReadOnlyList<VerifyFinding> Findings, IReadOnlyList<string>? ManualOnly = null, IReadOnlyList<string>? Fallback = null)
{
    /// <summary>流すよう勧めるシナリオ（判断できない変更があれば全部、無ければ絞った結果）。</summary>
    [System.Text.Json.Serialization.JsonIgnore] public IReadOnlyList<string> Advised => Fallback ?? Plan;
}

public sealed record VerifyStats(int Units, int Edges, int CrossKindsCount, IReadOnlyList<string> CrossKinds, int Elements, int ElementsLinked, int ElementsSure,
    int Events, int EventsLinked, int Points, int PointsLinked, IReadOnlyDictionary<string, int> PointsByKind, IReadOnlyList<string> Unlinked);

/// <summary>組み立てた照合の材料（<see cref="VerifyEngine.Build"/>）。</summary>
public sealed class VerifyModel
{
    public required IReadOnlyList<VUnit> Units { get; init; }
    public required Dictionary<VUnit, HashSet<VUnit>> Edges { get; init; }
    public required Dictionary<(VUnit, VUnit), string> EdgeWhy { get; init; }
    public required Dictionary<string, VPoint> Points { get; init; }
    public required Dictionary<string, VScenario> Scenarios { get; init; }
    public required Dictionary<string, HashSet<VUnit>> Entries { get; init; }
    public required Dictionary<(string Term, string Key), Dictionary<VUnit, string>> ElementLinks { get; init; }
    public required VerifyStats Stats { get; init; }
    /// <summary>0.69A: 道具モードで、試験する側の道具（StateScope 自身）の部品 → その部品が動くアダプタ（null = どのシナリオでも動く）。空なら道具モードでない。</summary>
    public IReadOnlyDictionary<VUnit, string?> Harness { get; init; } = new Dictionary<VUnit, string?>();
    public required IReadOnlyDictionary<string, string[]> Lines { get; init; }
    /// <summary>0.90A: 端末のプログラムのソースのフォルダと、フォルダの分からない端末（判断できない変更の判定に使う）。</summary>
    public IReadOnlyList<string> TerminalDirs { get; init; } = [];
    public IReadOnlyList<string> UnlocatedTerminals { get; init; } = [];
    public IReadOnlySet<string> FunctionlessCs { get; init; } = new HashSet<string>();
    /// <summary>0.84A: 単体テストの届き方（テストの関数が無ければ <see cref="TestReach.None"/>）。</summary>
    public TestReach Tests { get; init; } = TestReach.None;
    /// <summary>0.85A: C# 以外の言語（Java・Kotlin）の関数（照合の辺には入れない）と、言語の境目の推定の結び付き。</summary>
    public IReadOnlyList<VUnit> OtherUnits { get; init; } = [];
    public IReadOnlyDictionary<VUnit, List<CrossLink>> CrossLinks { get; init; } = new Dictionary<VUnit, List<CrossLink>>();
}

public static partial class VerifyEngine
{
    public const string IndexFormat = "statescope-index/1";

    [GeneratedRegex("\\$?@?\"((?:[^\"\\\\]|\\\\.)*)\"")] private static partial Regex CsString();
    [GeneratedRegex(@"\b([A-Z_a-z][A-Za-z0-9_]*)\s*\(")] private static partial Regex Call();
    [GeneratedRegex(@"(=>|\+=)")] private static partial Regex Wiring();
    [GeneratedRegex("(\\.On(<|\\()|addEventListener|\\+=|Btn\\(|\"\\w+\"\\s*,\\s*(async\\s*)?\\()")] private static partial Regex WiringHint();
    [GeneratedRegex(@"\b(Load|Loaded|Shown|ContentRendered|Activated|Startup)\s*\+=")] private static partial Regex Lifecycle();
    [GeneratedRegex(@"^(public |internal |sealed |static |abstract |partial )*(class|record|struct|interface|enum) ")] private static partial Regex TypeDecl();
    [GeneratedRegex(@"^app\.Map\w*\(")] private static partial Regex MapCut();
    // 0.82A: 行を囲む型の宣言（修飾子・属性の後ろの class / struct / record [struct|class] / interface / enum と名前）
    [GeneratedRegex(@"\b(class|struct|record|interface|enum)\s+(?:(?:struct|class)\s+)?([A-Za-z_]\w*)")] private static partial Regex TypeHead();
    [GeneratedRegex(@"^\s*namespace\s")] private static partial Regex NamespaceHead();
    [GeneratedRegex(@"^\s*(?:global\s+)?using\s[^(]*;\s*(?://.*)?$|^\s*namespace\s[\w.]+\s*;?\s*$")] private static partial Regex CsHeaderLine();

    /// <summary>0.82A: C# の <c>using …;</c>・<c>namespace …</c> の行（実行のふるまいを持たない。差分の「部品に当たらない行」に並べない）。</summary>
    public static bool CsHeader(string text) => CsHeaderLine().IsMatch(text);
    [GeneratedRegex("^app\\.(Map\\w*)(?:<\\w+>)?\\(\"([^\"]*)\"")] private static partial Regex MapHead();
    [GeneratedRegex(@"^\s*(?:async\s+)?function\s+(\w+)\s*\(")] private static partial Regex JsFunction();
    [GeneratedRegex("^\\s*\\$\\(\"(\\w+)\"\\)\\.addEventListener\\(\"(\\w+)\"")] private static partial Regex JsListener();
    [GeneratedRegex(@"^Main:Map(Get|Post|Put|Delete)\s+(\S+)")] private static partial Regex Endpoint();
    [GeneratedRegex("(?:\"|`|\\$\")(/api/[^\"`]*)")] private static partial Regex ApiRoute();
    // 0.68A（改善のサイクル）: URL の文字列（ws://{Address}/ws、http://host/path）の経路と、ふつうの型の中の .Map("/ws", Handler) の受け口
    [GeneratedRegex(@"(?:wss?|https?)://[^""/\s`]*(/[\w\-/{}.]+)")] private static partial Regex UrlRoute();
    [GeneratedRegex(@"\.Map(Get|Post|Put|Delete)?\(\s*""(/[^""]*)""\s*,\s*(\w+)\s*\)")] private static partial Regex MapHandler();
    [GeneratedRegex("method:\\s*\"POST\"")] private static partial Regex JsPost();
    [GeneratedRegex("SendAsync\\(\"(\\w+)\"")] private static partial Regex SignalSend();
    [GeneratedRegex("\\.On(?:<[^>]*(?:<[^>]*>)?[^>]*>)?\\(\"(\\w+)\"")] private static partial Regex SignalOn();
    [GeneratedRegex(@"\b(_\w+)\s*=")] private static partial Regex FieldAssign();
    [GeneratedRegex(@"SetAutomationId\((_?\w+)\s*,")] private static partial Regex SetAutomationId();
    // 0.68A（改善のサイクル）: Log(…)・LogInformation(…) だけでなく AgentLog.Info(…)・_log.Write(…) の形も
    [GeneratedRegex(@"\b\w*[Ll]og\w*(?:\.\w+)?\s*\(")] private static partial Regex LogCall();
    [GeneratedRegex(@"^([^\\\[\(\.\*\+\?\{\$\|]+)")] private static partial Regex LiteralHead();
    [GeneratedRegex(@"<AssemblyName>([^<]+)</AssemblyName>")] private static partial Regex AssemblyName();
    [GeneratedRegex(@"\{[^}]*\}")] private static partial Regex RouteParam();
    [GeneratedRegex(@"\$\{[^}]*\}")] private static partial Regex JsTemplateParam();

    /// <summary>記号の短い名前（型.メンバー）。"M:Ns.Type.Member(args)" → "Type.Member"。</summary>
    public static string Short(string symbol)
    {
        var s = symbol.Split('(')[0];
        if (s.Length > 1 && s[1] == ':') s = s[2..];
        var parts = s.Split('.');
        return string.Join(".", parts.Skip(Math.Max(0, parts.Length - 2)));
    }

    public static string NormRoute(string s)
    {
        s = s.Split('?')[0];
        s = JsTemplateParam().Replace(s, "{}");
        return RouteParam().Replace(s, "{}");
    }

    static string Last(VUnit u) => u.Name.Split('.')[^1];

    // ---------------------------------------------------------------- 1. 部品

    /// <summary>ファイルを含む一番深いプロジェクトのフォルダ（無ければ最初の区切り）。</summary>
    public static string ProjectDirOf(string file, IReadOnlyCollection<string> projectDirs) =>
        projectDirs.Where(d => file.StartsWith(d + "/", StringComparison.Ordinal)).OrderByDescending(d => d.Length).FirstOrDefault() ?? file.Split('/')[0];

    static List<string> ProjectDirs(VerifySource src) =>
        src.CsprojTexts.Keys.Select(k => k.Contains('/') ? k[..k.LastIndexOf('/')] : "").Where(d => d.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList();

    public static List<VUnit> LoadUnits(AnalysisGraph graph, VerifySource src)
    {
        var projects = ProjectDirs(src);
        var units = new List<VUnit>();
        var top = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var s in graph.Symbols.OrderBy(s => s.File, StringComparer.Ordinal).ThenBy(s => s.Symbol, StringComparer.Ordinal))
        {
            var lines = s.Lines;
            if (s.Symbol.Contains("<Main>$", StringComparison.Ordinal)) { top.Add(s.File); continue; }
            if (lines is not { Length: >= 2 } || lines[0] <= 0 || lines[1] < lines[0]) continue;
            if (s.Kind != "関数") continue;
            units.Add(new VUnit(s.File, Short(s.Symbol), lines[0], lines[1], "cs", ProjectDirOf(s.File, projects)));
        }
        // 最上位の文: 型の宣言の前まで。app.MapXxx( の行ごとに分ける（ほかは startup）
        foreach (var f in top)
        {
            if (!src.Files.TryGetValue(f, out var text)) continue;
            int end = text.Length;
            for (int i = 0; i < text.Length; i++) if (TypeDecl().IsMatch(text[i])) { end = i + 1; break; }
            var cuts = new List<int>();
            for (int i = 1; i <= end && i <= text.Length; i++) if (i < end && MapCut().IsMatch(text[i - 1])) cuts.Add(i);
            var bounds = new List<(int A, int B)>();
            int prev = 1;
            foreach (var i in cuts) { bounds.Add((prev, i - 1)); prev = i; }
            bounds.Add((prev, end - 1));
            foreach (var (a, b) in bounds)
            {
                var head = a - 1 < text.Length ? text[a - 1] : "";
                var m = MapHead().Match(head);
                var name = m.Success ? $"Main:{m.Groups[1].Value} {m.Groups[2].Value}" : a == 1 ? "Main:startup" : $"Main:{a}";
                units.Add(new VUnit(f, name, a, b, "cs-top", ProjectDirOf(f, projects)));
            }
        }
        // HTML の中の JS
        foreach (var (rel, text) in src.Files.Where(p => p.Key.EndsWith(".html", StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            for (int i = 1; i <= text.Length; i++)
            {
                var l = text[i - 1];
                var mf = JsFunction().Match(l);
                var ml = mf.Success ? Match.Empty : JsListener().Match(l);
                if (!mf.Success && !ml.Success) continue;
                var name = mf.Success ? mf.Groups[1].Value : $"on:{ml.Groups[1].Value}.{ml.Groups[2].Value}";
                int depth = 0, j = i;
                for (j = i; j <= text.Length; j++)
                {
                    depth += text[j - 1].Count(ch => ch == '{') - text[j - 1].Count(ch => ch == '}');
                    if ((depth <= 0 && j > i) || (depth <= 0 && l.Contains('{') && text[j - 1].TrimEnd().EndsWith(");", StringComparison.Ordinal))) break;
                }
                units.Add(new VUnit(rel, name, i, Math.Min(j, text.Length), "js", ProjectDirOf(rel, projects)));
            }
            units.Add(new VUnit(rel, "script", 1, text.Length, "js-top", ProjectDirOf(rel, projects)));
        }
        // 0.79A: TypeScript / TSX の画面と、画面からの要求の受け口（VerifyEngineTs.cs）
        AddTsUnits(units, src, projects);
        AddBridgeUnits(units, src);
        return units;
    }

    /// <summary>行を含む一番小さい部品。無ければ、.cs では欄の初期化子とみなして、その行を囲む型の次のコンストラクタ（無ければ最後の）。列挙型の中・コンストラクタの無い型・型の外は null。</summary>
    public static VUnit? UnitAt(IReadOnlyList<VUnit> units, IReadOnlyDictionary<string, string[]> lines, string file, int line)
    {
        VUnit? best = null;
        foreach (var u in units)
            if (u.File == file && u.Start <= line && line <= u.End && (best is null || u.End - u.Start < best.End - best.Start)) best = u;
        // 0.82A [仮案-68]: 処理の外の行は、その行を囲む型のコンストラクタにだけ寄せる（欄の初期化子）。列挙型の中・コンストラクタの無い型・
        // 型の外の行は、どの部品にも寄せない（0.81A の差分で、列挙型に 1 語足した行が別の型 LogRootName のコンストラクタに付き、全シナリオを選んだ）。
        // 寄せなかった行は呼び出し側が「部品に当たらない行」として出す（黙って捨てない）
        if (best is null && file.EndsWith(".cs", StringComparison.Ordinal) && lines.TryGetValue(file, out var text) && EnclosingType(text, line) is { } t)
        {
            var ctors = units.Where(u => u.File == file && u.Name == t.Name + ".#ctor").OrderBy(u => u.Start).ToList();
            best = ctors.FirstOrDefault(u => u.Start > line) ?? ctors.LastOrDefault();
        }
        return best;
    }

    /// <summary>
    /// 0.82A: C# の行を囲む型（一番内側）。その行自身が型の宣言ならその型。上へたどって、行を囲む <c>{</c> を開いた行（か、<c>{</c> だけの行の 1 つ上）の宣言を見る。
    /// 型でない塊（プロパティ・初期化子の中括弧など）はもう一段外へ。名前空間・ファイルの先頭まで型が無ければ null。文字列・コメントの中の括弧は数えない。
    /// </summary>
    internal static (string Kind, string Name)? EnclosingType(string[] text, int line)
    {
        if (line < 1 || line > text.Length) return null;
        if (TypeHead().Match(StripComment(text[line - 1])) is { Success: true } self) return (self.Groups[1].Value, self.Groups[2].Value);
        int bal = 0;
        for (int i = line - 1; i >= 1; i--)
        {
            bal += BracketDelta(text[i - 1], "{", "}");
            if (bal <= 0) continue;
            var head = TypeHead().Match(StripComment(text[i - 1]));
            if (!head.Success && text[i - 1].TrimStart().StartsWith('{') && i >= 2) head = TypeHead().Match(StripComment(text[i - 2]));
            if (head.Success) return (head.Groups[1].Value, head.Groups[2].Value);
            if (NamespaceHead().IsMatch(text[i - 1]) || (i >= 2 && NamespaceHead().IsMatch(text[i - 2]))) return null;
            bal = 0;
        }
        return null;
    }

    static string StripComment(string l) { var k = l.IndexOf("//", StringComparison.Ordinal); return k < 0 ? l : l[..k]; }

    /// <summary>
    /// 0.82A [仮案-68]: 1 行の括弧の増減（開く − 閉じる）。文字列（<c>'…'</c> <c>"…"</c> <c>`…`</c>、行の中で閉じるもの）とコメント（<c>//</c> 以降）の中は数えない。
    /// 0.81A まではコメントの「4) …」の <c>)</c> まで数え、自己検査の関数が途中で終わったことになり、後ろの行がファイルの残り（module）に落ちていた。
    /// 英字・数字の直後の <c>'</c> は地の文のアポストロフィ（JSX の <c>Don't</c>）として文字列にしない。
    /// 行をまたぐ文字列（テンプレート文字列など）・正規表現・C# の逐語的文字列の末尾の <c>\"</c> の中の括弧は数える（割り切り）。
    /// </summary>
    internal static int BracketDelta(string line, string open = "{([", string close = "})]")
    {
        int d = 0;
        char q = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (q != '\0')
            {
                if (ch == '\\') i++;
                else if (ch == q) q = '\0';
                continue;
            }
            if (ch == '\'' && i > 0 && char.IsLetterOrDigit(line[i - 1])) continue;   // 地の文のアポストロフィ（JSX の Don't）。文字列はここから始まらない
            if (ch is '\'' or '"' or '`') { q = ch; continue; }
            if (ch == '/' && i + 1 < line.Length && line[i + 1] == '/') break;
            if (open.Contains(ch)) d++;
            else if (close.Contains(ch)) d--;
        }
        return d;
    }

    // ---------------------------------------------------------------- 2. 辺

    /// <summary>イベントの処理を登録する行（lambda の中の呼び出しは、その時には動かない）。起動の出来事（Load など）は登録でなく実行。</summary>
    static bool IsWiring(string line, IReadOnlyCollection<string> elementNames)
    {
        if (!Wiring().IsMatch(line) || Lifecycle().IsMatch(line)) return false;
        if (WiringHint().IsMatch(line)) return true;
        return elementNames.Any(n => line.Contains($"\"{n}\"", StringComparison.Ordinal));
    }

    static IEnumerable<(int Line, string Text)> Body(VUnit u, IReadOnlyDictionary<string, string[]> lines, IReadOnlyList<VUnit> units)
    {
        if (!lines.TryGetValue(u.File, out var text)) yield break;
        var inner = Inner(u, units);
        for (int i = u.Start; i <= u.End && i <= text.Length; i++)
        {
            if (inner is not null && inner.Any(r => r.Start <= i && i <= r.End)) continue;
            yield return (i, text[i - 1]);
        }
    }

    static void Add(Dictionary<VUnit, HashSet<VUnit>> edges, VUnit a, VUnit b)
    {
        if (!edges.TryGetValue(a, out var set)) edges[a] = set = new();
        set.Add(b);
    }

    public static (Dictionary<VUnit, HashSet<VUnit>> Edges, Dictionary<(VUnit, VUnit), string> Why) BuildEdges(AnalysisGraph graph, IReadOnlyList<VUnit> units,
        IReadOnlyDictionary<string, string[]> lines, IReadOnlyCollection<string> elementNames)
    {
        var wired = new Dictionary<VUnit, HashSet<string>>();
        var called = new Dictionary<VUnit, HashSet<string>>();
        foreach (var u in units)
        {
            wired[u] = new(StringComparer.Ordinal); called[u] = new(StringComparer.Ordinal);
            foreach (var (_, l) in Body(u, lines, units))
            {
                var names = Call().Matches(l).Select(m => m.Groups[1].Value);
                (IsWiring(l, elementNames) ? wired[u] : called[u]).UnionWith(names);
            }
        }
        var edges = new Dictionary<VUnit, HashSet<VUnit>>();
        var why = new Dictionary<(VUnit, VUnit), string>();
        var symUnit = units.Where(u => u.Kind == "cs").GroupBy(u => u.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        // 2a. 解析の呼び出し（記号 → 記号）。登録の行でだけ呼ぶ名前は除く。
        //     0.79A: 要求の受け口（Bridge:x.y）を持つ関数は、受け口の外で呼ぶ名前だけ（受け口の中の呼び出しは受け口の部品から。2f）
        var hasReg = units.Where(u => u.Kind == "cs" && Inner(u, units) is not null).ToHashSet();
        foreach (var c in graph.Calls)
            foreach (var us in symUnit.GetValueOrDefault(Short(c.From)) ?? [])
                foreach (var ud in symUnit.GetValueOrDefault(Short(c.To)) ?? [])
                {
                    var n = Last(ud);
                    if (hasReg.Contains(us) && !wired[us].Contains(n) && !called[us].Contains(n)) continue;
                    if (us != ud && !(wired[us].Contains(n) && !called[us].Contains(n))) Add(edges, us, ud);
                }
        // 2b. 文字の上の呼び出し（最上位の文・JS・lambda の中）
        var meth = units.GroupBy(u => u.Name.Split('.')[^1].Split(':')[^1], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        foreach (var u in units)
            foreach (var (_, l) in Body(u, lines, units))
            {
                if (IsWiring(l, elementNames)) continue;
                foreach (Match m in Call().Matches(l))
                    foreach (var v in meth.GetValueOrDefault(m.Groups[1].Value) ?? [])
                    {
                        if (v == u || u.IsJs != v.IsJs || u.IsTs || v.IsTs) continue;   // ts は 2f
                        if (u.IsJs && v.File != u.File) continue;
                        if (!u.IsJs && v.Dir != u.Dir) continue;
                        Add(edges, u, v);
                    }
            }
        // 2e. 0.69A（改善のサイクル 2 回目）: 欄の初期化子。欄を読む処理（解析の data）→ 欄の宣言の行（処理の外）で呼ぶ処理
        //     例: static readonly bool Enabled = ReadEnabled(); を読む Enqueue → ReadEnabled（プローブの有効の判定、StateScope の M4）
        var initCalls = new Dictionary<(string Dir, string Field), List<VUnit>>();
        List<VUnit> InitTargets(string dir, string field)
        {
            if (initCalls.TryGetValue((dir, field), out var got)) return got;
            var found = new List<VUnit>();
            var rx = new Regex($@"\b{Regex.Escape(field)}\s*=\s*[^=>]");
            foreach (var (f, text) in lines.Where(p => p.Key.EndsWith(".cs", StringComparison.Ordinal)))
            {
                if (!units.Any(u => u.File == f && u.Dir == dir)) continue;
                for (int i = 1; i <= text.Length; i++)
                {
                    if (!rx.IsMatch(text[i - 1]) || units.Any(u => u.File == f && u.Kind == "cs" && u.Start <= i && i <= u.End)) continue;
                    foreach (Match m in Call().Matches(text[i - 1]))
                        found.AddRange((meth.GetValueOrDefault(m.Groups[1].Value) ?? []).Where(v => v.Dir == dir && !v.IsJs));
                }
            }
            return initCalls[(dir, field)] = found.Distinct().ToList();
        }
        foreach (var d in graph.Data.Where(d => d.Target.StartsWith("F:", StringComparison.Ordinal) || d.Target.StartsWith("P:", StringComparison.Ordinal)))
        {
            var field = d.Target.Split('(')[0].Split('.')[^1];
            foreach (var reader in symUnit.GetValueOrDefault(Short(d.Symbol)) ?? [])
                foreach (var t in InitTargets(reader.Dir, field))
                    if (t != reader) { Add(edges, reader, t); why.TryAdd((reader, t), $"欄の初期化子 {field}"); }
        }

        // 2c. HTTP: クライアントの経路の文字列 → サーバーの MapXxx の経路
        var endpoints = units.Select(u => (U: u, M: Endpoint().Match(u.Name))).Where(x => x.M.Success)
            .Select(x => (Method: x.M.Groups[1].Value.ToUpperInvariant(), Route: NormRoute(x.M.Groups[2].Value), x.U)).ToList();
        foreach (var u in units.Where(u => u.Kind == "cs"))
            foreach (var (_, l) in Body(u, lines, units))
                foreach (Match m in MapHandler().Matches(l))
                    foreach (var h in (meth.GetValueOrDefault(m.Groups[3].Value) ?? []).Where(h => h.Dir == u.Dir && !h.IsJs))
                        endpoints.Add((m.Groups[1].Value.Length > 0 ? m.Groups[1].Value.ToUpperInvariant() : "ANY", NormRoute(m.Groups[2].Value), h));
        foreach (var u in units.Where(u => u.Kind != "cs-top"))
            foreach (var (_, l) in Body(u, lines, units))
                foreach (Match m in ApiRoute().Matches(l).Concat(UrlRoute().Matches(l)))
                {
                    var route = NormRoute(m.Groups[1].Value);
                    string? method = u.IsJs ? (JsPost().IsMatch(l) ? "POST" : "GET") : l.Contains("Post", StringComparison.Ordinal) ? "POST" : l.Contains("Get", StringComparison.Ordinal) ? "GET" : null;
                    foreach (var (em, er, eu) in endpoints)
                        if (er == route && eu != u && (method is null || em == "ANY" || method == em)) { Add(edges, u, eu); why[(u, eu)] = em == "ANY" ? $"URL {er}" : $"HTTP {em} {er}"; }
                }
        // 2d. メッセージ: SendAsync("x") → On<...>("x") の行の部品と、その行で呼ぶ部品
        var sends = new SortedDictionary<string, List<VUnit>>(StringComparer.Ordinal);
        var ons = new Dictionary<string, List<(VUnit U, string Line)>>(StringComparer.Ordinal);
        foreach (var u in units)
            foreach (var (_, l) in Body(u, lines, units))
            {
                foreach (Match m in SignalSend().Matches(l)) { if (!sends.TryGetValue(m.Groups[1].Value, out var s)) sends[m.Groups[1].Value] = s = new(); s.Add(u); }
                foreach (Match m in SignalOn().Matches(l)) { if (!ons.TryGetValue(m.Groups[1].Value, out var o)) ons[m.Groups[1].Value] = o = new(); o.Add((u, l)); }
            }
        foreach (var (msg, us) in sends)
            foreach (var u in us)
                foreach (var (v, l) in ons.GetValueOrDefault(msg) ?? [])
                {
                    var targets = new HashSet<VUnit> { v };
                    foreach (Match c in Call().Matches(l)) targets.UnionWith((meth.GetValueOrDefault(c.Groups[1].Value) ?? []).Where(w => w.Dir == v.Dir));
                    foreach (var t in targets) if (t != u) { Add(edges, u, t); why[(u, t)] = $"message '{msg}'"; }
                }
        // 2f. 0.79A: ts の呼び出し・JSX・画面の要求 → 受け口、受け口 → C# の Type.Method
        AddTsEdges(units, lines, edges, why);
        return (edges, why);
    }

    public static HashSet<VUnit> Closure(IEnumerable<VUnit> starts, Dictionary<VUnit, HashSet<VUnit>> edges, IReadOnlySet<VUnit>? stop = null)
    {
        var seen = new HashSet<VUnit>(starts);
        var stack = new Stack<VUnit>(seen.Where(u => stop is null || !stop.Contains(u)));
        while (stack.Count > 0)
            foreach (var v in edges.GetValueOrDefault(stack.Pop()) ?? [])
                if (seen.Add(v) && (stop is null || !stop.Contains(v))) stack.Push(v);
        return seen;
    }

    static Dictionary<VUnit, HashSet<VUnit>> Reverse(Dictionary<VUnit, HashSet<VUnit>> edges)
    {
        var r = new Dictionary<VUnit, HashSet<VUnit>>();
        foreach (var (u, vs) in edges) foreach (var v in vs) Add(r, v, u);
        return r;
    }

    // ---------------------------------------------------------------- 3. 結び付き

    static string S(JsonNode? n) => n?.GetValue<string>() ?? "";
    static string? Sn(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static IEnumerable<JsonNode> Arr(JsonNode? n) => n is JsonArray a ? a.Where(x => x is not null).Select(x => x!) : [];

    /// <summary>端末 → ソースのフォルダ（起動の実行ファイルの名前 = csproj の AssemblyName。web・ログ・データ源はサーバーのフォルダ）[仮案-53]。</summary>
    public static Dictionary<string, string?> TerminalDirs(JsonNode index, VerifySource src)
    {
        var asm = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, text) in src.CsprojTexts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            // 0.68A: どの深さのプロジェクトも（root/<dir>/x.csproj だけでなく src/<dir>/x.csproj も）。フォルダは csproj のあるフォルダ
            int slash = path.LastIndexOf('/');
            if (slash <= 0) continue;
            var m = AssemblyName().Match(text);
            asm[m.Success ? m.Groups[1].Value : Path.GetFileNameWithoutExtension(path[(slash + 1)..])] = path[..slash];
        }
        var outDirs = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? serverDir = null;
        foreach (var t in Arr(index["terminals"]))
            if (Sn(t["launch"]?["file"]) is { } file)
            {
                var d = asm.GetValueOrDefault(Regex.Replace(file, @"\.exe$", "", RegexOptions.IgnoreCase));
                outDirs[S(t["name"])] = d;
                if (S(t["adapter"]) == "log") serverDir = d;
            }
        foreach (var t in Arr(index["terminals"]))
        {
            var name = S(t["name"]);
            if (outDirs.GetValueOrDefault(name) is not null) continue;
            var adapter = S(t["adapter"]);
            if (adapter is "web" or "http" or "log") outDirs[name] = serverDir;
            if (Sn(t["like"]) is { } like) outDirs[name] = outDirs.GetValueOrDefault(like);
        }
        return outDirs;
    }

    static void SetLink(Dictionary<(string, string), Dictionary<VUnit, string>> links, (string, string) key, VUnit u, string why, bool overwrite)
    {
        if (!links.TryGetValue(key, out var d)) links[key] = d = new();
        if (overwrite) d[u] = why; else d.TryAdd(u, why);
    }

    [GeneratedRegex(@"AutomationId=""\{Binding[^""]*StringFormat=([^}{]*)\{0\}")] private static partial Regex XamlIdFormat();
    [GeneratedRegex(@"x:Name=""(\w+)""")] private static partial Regex XamlXName();

    static bool XamlNamed(string line, string key) =>
        line.Contains($"x:Name=\"{key}\"", StringComparison.Ordinal) || line.Contains($" Name=\"{key}\"", StringComparison.Ordinal)
        || line.Contains($"AutomationProperties.AutomationId=\"{key}\"", StringComparison.Ordinal)
        // 書式で作る AutomationId（{Binding Id, StringFormat=pick_{0}}）は、書式の前の部分が合えば（推定）
        || (XamlIdFormat().Match(line) is { Success: true } fm && fm.Groups[1].Value.Length > 0 && key.StartsWith(fm.Groups[1].Value, StringComparison.Ordinal));

    [GeneratedRegex("(\\w+)=\"([A-Za-z_]\\w*)\"")] private static partial Regex XamlAttr();

    /// <summary>XAML の名前の付いた要素: 要素のタグ（名前の行から &gt; まで）のイベントの属性の値がコードビハインドの処理の名前なら「確実」、その欄を使う処理も「確実」。</summary>
    static void LinkXaml(Dictionary<(string, string), Dictionary<VUnit, string>> links, (string, string) key, IReadOnlyList<VUnit> units,
        IReadOnlyDictionary<string, string[]> lines, string xamlFile, string[] text, int line, string name)
    {
        var behind = units.Where(u => u.File == xamlFile + ".cs").ToList();
        if (behind.Count == 0) return;
        var tag = new System.Text.StringBuilder();
        int start = line;
        while (start > 1 && !text[start - 1].TrimStart().StartsWith('<')) start--;   // タグの始まり（属性が複数行のとき）
        for (int j = start; j <= text.Length; j++)
        {
            tag.Append(text[j - 1]).Append(' ');
            if (text[j - 1].Contains('>')) break;
        }
        foreach (Match m in XamlAttr().Matches(tag.ToString()))
        {
            if (m.Groups[1].Value is "Name" or "Style" or "Tag" or "GroupName" or "Content") continue;
            foreach (var v in behind.Where(v => Last(v) == m.Groups[2].Value))
                SetLink(links, key, v, $"XAML のイベント {m.Groups[1].Value}（確実）", overwrite: false);
        }
        var rx = new Regex($@"\b{Regex.Escape(name)}\b");
        foreach (var v in behind)
            if (Body(v, lines, units).Any(b => rx.IsMatch(b.Text))) SetLink(links, key, v, $"欄 {name} を使う（確実）", overwrite: false);
        if (links.TryGetValue(key, out var got) && got.Count > 0) return;
        // テンプレートの中の要素（行ごとの TextBlock・書式の AutomationId）は欄にならない: 名前の付いた一番近い入れ物（字下げの浅い x:Name）を使う処理に（推定）
        int indent = text[line - 1].Length - text[line - 1].TrimStart().Length;
        for (int j = line - 1; j >= 1; j--)
        {
            var t = text[j - 1];
            int ind = t.Length - t.TrimStart().Length;
            if (ind >= indent || XamlXName().Match(t) is not { Success: true } xm) continue;
            var host = xm.Groups[1].Value;
            var hrx = new Regex($@"\b{Regex.Escape(host)}\b");
            foreach (var v in behind)
                if (Body(v, lines, units).Any(b => hrx.IsMatch(b.Text))) SetLink(links, key, v, $"入れ物 {host} を使う（推定）", overwrite: false);
            if (links.TryGetValue(key, out var g2) && g2.Count > 0) return;
            indent = ind;
        }
    }

    public static Dictionary<(string Term, string Key), Dictionary<VUnit, string>> LinkElements(JsonNode index, IReadOnlyList<VUnit> units,
        IReadOnlyDictionary<string, string[]> lines, Dictionary<string, string?> tdirs)
    {
        var links = new Dictionary<(string, string), Dictionary<VUnit, string>>();
        foreach (var t in Arr(index["terminals"]))
        {
            var name = S(t["name"]);
            var d = Sn(t["like"]) is { } like ? tdirs.GetValueOrDefault(like) : tdirs.GetValueOrDefault(name);
            if (d is null) continue;
            var files = lines.Keys.Where(f => f.StartsWith(d + "/", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            foreach (var el in Arr(t["elements"]))
            {
                var key = Sn(el["id"]) ?? S(el["key"]);
                var elKey = S(el["key"]);
                var css = Sn(el["css"]);
                foreach (var f in files)
                {
                    var text = lines[f];
                    bool html = f.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                    for (int i = 1; i <= text.Length; i++)
                    {
                        var l = text[i - 1];
                        bool hit = l.Contains($"\"{key}\"", StringComparison.Ordinal) || (html && (l.Contains($"data-testid=\"{key}\"", StringComparison.Ordinal) || l.Contains($"id=\"{key}\"", StringComparison.Ordinal)));
                        if (IsTsFile(f))
                        {
                            // 0.79A: tsx の id は '…' でも書く。動的な id と onClick={name} は LinkTsElement
                            // 0.82A [仮案-68]: 名前の文字列は、属性（id="x"・id={'x'}・id: 'x'・data-testid・id={c ? 'x' : 'y'}）として書いた所だけ。
                            // 自己検査などが要素を探すために書いた id（$('#x')・['x', …]）は、その要素を出す部品ではない（0.81A まで全シナリオを選ぶ原因だった）
                            hit = TsIdAttr(l, key);
                            if (hit && UnitAt(units, lines, f, i) is { } tu) SetLink(links, (name, elKey), tu, "名前の文字列（確実）", overwrite: true);
                            LinkTsElement(links, (name, elKey), key, units, lines, f, l, i, hit);
                            continue;
                        }
                        if (css is not null && !hit) hit = l.Contains(css, StringComparison.Ordinal);
                        if (f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        {
                            // 0.68A（改善のサイクル）: XAML の要素（x:Name / Name / AutomationId）→ 同じ要素のイベントの処理（コードビハインド）と、その欄を使う処理
                            if (XamlNamed(l, key)) LinkXaml(links, (name, elKey), units, lines, f, text, i, key);
                            continue;
                        }
                        if (!hit) continue;
                        var u = UnitAt(units, lines, f, i);
                        if (u is null) continue;
                        SetLink(links, (name, elKey), u, "名前の文字列（確実）", overwrite: true);
                        foreach (Match c in Call().Matches(l))
                            foreach (var v in units.Where(v => v.File == f && Last(v) == c.Groups[1].Value && v != u))
                                SetLink(links, (name, elKey), v, "同じ行で呼ぶ処理（推定）", overwrite: false);
                        var fm = FieldAssign().Match(l);
                        if (!fm.Success) fm = SetAutomationId().Match(l);
                        if (fm.Success && f.EndsWith(".cs", StringComparison.Ordinal))
                        {
                            var field = fm.Groups[1].Value;
                            var rx = new Regex($@"\b{Regex.Escape(field)}\b");
                            foreach (var v in units.Where(v => v.File == f && v != u))
                                if (Body(v, lines, units).Any(b => rx.IsMatch(b.Text))) SetLink(links, (name, elKey), v, $"欄 {field} を使う（確実）", overwrite: false);
                        }
                        if (html)
                            foreach (var v in units.Where(v => v.File == f && v.Name.StartsWith($"on:{key}.", StringComparison.Ordinal)))
                                SetLink(links, (name, elKey), v, "イベントの処理（確実）", overwrite: false);
                    }
                }
            }
        }
        return links;
    }

    public static Dictionary<(string Term, string Name), Dictionary<VUnit, string>> LinkEvents(JsonNode index, IReadOnlyList<VUnit> units,
        IReadOnlyDictionary<string, string[]> lines, Dictionary<string, string?> tdirs)
    {
        var outLinks = new Dictionary<(string, string), Dictionary<VUnit, string>>();
        foreach (var t in Arr(index["terminals"]))
        {
            var term = S(t["name"]);
            var d = tdirs.GetValueOrDefault(term);
            var files = d is null ? [] : lines.Keys.Where(f => f.StartsWith(d + "/", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            foreach (var ev in Arr(t["events"]))
            {
                var evName = S(ev["name"]);
                if (Sn(ev["probe"]) is { } probe)
                    foreach (var f in files)
                        for (int i = 1; i <= lines[f].Length; i++)
                            if (lines[f][i - 1].Contains($"\"{probe}\"", StringComparison.Ordinal) && UnitAt(units, lines, f, i) is { } u)
                                SetLink(outLinks, (term, evName), u, "プローブの名前（確実）", overwrite: true);
                if (Sn(ev["log"]?["pattern"]) is { } pattern)
                {
                    var lm = LiteralHead().Match(pattern.TrimStart('^'));
                    if (!lm.Success) continue;
                    var lit = lm.Groups[1].Value;
                    foreach (var f in files)
                        for (int i = 1; i <= lines[f].Length; i++)
                        {
                            var l = lines[f][i - 1];
                            if (!LogCall().IsMatch(l)) continue;
                            if (CsString().Matches(l).Any(m => m.Groups[1].Value.StartsWith(lit, StringComparison.Ordinal)) && UnitAt(units, lines, f, i) is { } u)
                                SetLink(outLinks, (term, evName), u, $"ログの文 '{lit.Trim()}'（推定）", overwrite: true);
                        }
                }
            }
        }
        return outLinks;
    }

    public static Dictionary<(string Term, string Key), Dictionary<VUnit, string>> LinkData(JsonNode index, IReadOnlyList<VUnit> units)
    {
        var outLinks = new Dictionary<(string, string), Dictionary<VUnit, string>>();
        foreach (var t in Arr(index["terminals"]))
        {
            if (S(t["adapter"]) != "http" || Sn(t["http"]?["urlPath"]) is not { } path) continue;
            var route = NormRoute(path);
            foreach (var u in units)
            {
                var m = Regex.Match(u.Name, @"^Main:MapGet\s+(\S+)");
                if (!m.Success || NormRoute(m.Groups[1].Value) != route) continue;
                foreach (var key in Arr(t["data"]).Select(S))
                    SetLink(outLinks, (S(t["name"]), key.Split('.')[0]), u, $"データ源 GET {route}（確実）", overwrite: true);
            }
        }
        return outLinks;
    }

    // ---------------------------------------------------------------- 4. 確認点とシナリオ

    public const string NeverPoint = "起きてはいけない組み合わせ";

    /// <summary>never の規則が見る端末（値・状態・出来事）。</summary>
    static IEnumerable<string> NeverTerminals(JsonNode nv) => Arr(nv["refs"]).Select(S).Concat((nv["states"] as JsonObject ?? []).Select(p => p.Key + ".")).Concat(Sn(nv["event"]) is { } e ? [e] : []).Select(r => r.Split('.')[0]).Distinct();

    /// <summary>
    /// 0.89A [仮案-79]: StateScope 1.64A の HTTP の確認が呼ぶサーバーの入口（<c>Main:MapPost /api/…</c>）。経路の <c>{番号}</c> はどの文字にも、確認の URL の <c>${変数}</c> はどの経路の部分にも合う。
    /// </summary>
    public static List<VUnit> HttpCheckUnits(JsonNode http, IReadOnlyList<VUnit> units)
    {
        string[] Parts(string p) => Uri.UnescapeDataString(p).Trim('/').Split('/');
        var want = Parts(S(http["urlPath"])); var method = S(http["method"]);
        return units.Where(u => Regex.Match(u.Name, @"^Main:Map(\w+)\s+(\S+)") is { Success: true } m
            && (m.Groups[1].Value.Equals(method, StringComparison.OrdinalIgnoreCase) || (method == "HEAD" && m.Groups[1].Value == "Get"))
            && Parts(m.Groups[2].Value) is var have && have.Length == want.Length
            && have.Zip(want).All(x => x.First.StartsWith('{') || x.Second.Contains("${") || x.First.Equals(x.Second, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    public static Dictionary<string, VPoint> BuildPoints(JsonNode index, Dictionary<(string, string), Dictionary<VUnit, string>> el,
        Dictionary<(string, string), Dictionary<VUnit, string>> ev, Dictionary<(string, string), Dictionary<VUnit, string>> data)
    {
        var pts = new Dictionary<string, VPoint>(StringComparer.Ordinal);
        void Fill(VPoint p, string term, IEnumerable<string> elements)
        {
            foreach (var e in elements)
            {
                foreach (var (u, w) in el.GetValueOrDefault((term, e)) ?? []) p.Units[u] = w;
                foreach (var (u, w) in data.GetValueOrDefault((term, e)) ?? []) p.Units[u] = w;
            }
        }
        void Op(string term, string element, string kind)
        {
            var key = $"op:{term}:{element}.{kind}";
            if (pts.ContainsKey(key)) return;
            var p = new VPoint(key, "操作", term);
            Fill(p, term, [element]);
            pts[key] = p;
        }
        foreach (var t in Arr(index["terminals"]))
        {
            var n = S(t["name"]);
            foreach (var s in Arr(t["states"]))
            {
                var p = new VPoint($"state:{n}.{S(s["name"])}", "状態", n);
                Fill(p, n, Arr(s["elements"]).Select(S));
                pts[p.Key] = p;
                foreach (var a in Arr(s["actions"])) foreach (var op in Arr(a["ops"])) Op(n, S(op["element"]), S(op["kind"]));
            }
            foreach (var f in Arr(t["forbidden"]))
            {
                var key = $"forbid:{n}:{Sn(f["name"]) ?? Sn(f["dialog"]) ?? Sn(f["process"])}";
                pts[key] = new VPoint(key, "禁止", n) { Always = true };
            }
            foreach (var e in Arr(t["events"]))
            {
                var p = new VPoint($"event:{n}.{S(e["name"])}", "出来事", n);
                foreach (var (u, w) in ev.GetValueOrDefault((n, S(e["name"]))) ?? []) p.Units[u] = w;
                pts[p.Key] = p;
            }
            foreach (var h in Arr(t["dialogs"]))
            {
                var p = new VPoint($"dialog:{n}.{S(h["name"])}", "ダイアログの扱い", n) { Always = true };
                Fill(p, n, Arr(h["ops"]).Select(o => S(o["element"])));
                pts[p.Key] = p;
            }
        }
        foreach (var c in Arr(index["constraints"]))
        {
            var p = new VPoint($"constraint:{S(c["name"])}", "制約", S(c["when"]?["terminal"])) { Constraint = c };
            foreach (var r in Arr(c["refs"]).Select(S).Where(r => r.Contains('.')))
            {
                var i = r.IndexOf('.');
                Fill(p, r[..i], [r[(i + 1)..]]);
            }
            foreach (var side in new[] { c["when"], c["then"] })
                if (Sn(side?["event"]) is { } e)
                    foreach (var (u, w) in ev.GetValueOrDefault((S(side!["terminal"]), e)) ?? []) p.Units[u] = w;
            pts[p.Key] = p;
        }
        foreach (var a in Arr(index["agreements"]))
        {
            var p = new VPoint($"agreement:{S(a["name"])}", "一致", "") { Agreement = a };
            foreach (var r in Arr(a["refs"]).Select(S).Where(r => r.Contains('.')))
            {
                var i = r.IndexOf('.');
                Fill(p, r[..i], [r[(i + 1)..]]);
            }
            pts[p.Key] = p;
        }
        // 0.89A [仮案-79]: StateScope 1.65A の never（端末をまたぐ、起きてはいけない組み合わせ）。ふだん効かせない規則（off）は確認点にしない
        foreach (var nv in Arr(index["never"]).Where(x => x["off"] is null))
        {
            var p = new VPoint($"never:{S(nv["name"])}", NeverPoint, "") { Agreement = nv };
            foreach (var r in Arr(nv["refs"]).Select(S).Where(r => r.Contains('.')))
            {
                var i = r.IndexOf('.');
                Fill(p, r[..i], [r[(i + 1)..]]);
            }
            foreach (var (t, s) in nv["states"] as JsonObject ?? [])
                foreach (var (u, w) in pts.GetValueOrDefault($"state:{t}.{S(s)}")?.Units ?? []) p.Units[u] = w;
            if (Sn(nv["event"]) is { } nev && nev.IndexOf('.') is > 0 and var nd)
                foreach (var (u, w) in ev.GetValueOrDefault((nev[..nd], nev[(nd + 1)..])) ?? []) p.Units[u] = w;
            pts[p.Key] = p;
        }
        foreach (var sc in Arr(index["scenarios"]))
            foreach (var st in Arr(sc["steps"]))
                foreach (var op in Arr(st["ops"])) Op(S(st["on"]), S(op["element"]), S(op["kind"]));
        return pts;
    }

    /// <summary>端末を起動すると動く部品（入口: 解析の入口・コンストラクタ・最上位の文・JS の最上位）[仮案-53]。</summary>
    public static Dictionary<string, HashSet<VUnit>> EntryUnits(JsonNode index, IReadOnlyList<VUnit> units, Dictionary<string, string?> tdirs, AnalysisGraph graph)
    {
        var entries = new Dictionary<string, HashSet<VUnit>>(StringComparer.Ordinal);
        // 0.68A（改善のサイクル）: XAML のイベントの処理は、起動で動く入口でなく操作で動く（要素の結び付きでシナリオに入る）。起動の出来事（Loaded など）だけ入口に
        var mainSyms = graph.Entries.Where(e => e.Kind == "main").Select(e => Short(e.Symbol)).ToHashSet(StringComparer.Ordinal);   // 0.68A: static Main（最上位の文でない入口）
        var entSyms = graph.Entries.Where(e => e.Kind != "XAMLイベント" || Regex.IsMatch(Short(e.Symbol).Split('.')[^1], "(Loaded|Initialized|ContentRendered|Activated|Startup)"))
            .Select(e => Short(e.Symbol)).ToHashSet(StringComparer.Ordinal);
        foreach (var t in Arr(index["terminals"]))
        {
            var name = S(t["name"]);
            var adapter = S(t["adapter"]);
            var d = tdirs.GetValueOrDefault(name);
            var set = entries[name] = new();
            if (d is null) continue;
            foreach (var u in units.Where(u => u.Dir == d))
            {
                bool html = u.File.EndsWith(".html", StringComparison.OrdinalIgnoreCase);
                if (adapter == "web" && !html) continue;
                if (adapter != "web" && html) continue;
                if (adapter is "log" or "http") { if (u.Name == "Main:startup" || mainSyms.Contains(u.Name)) set.Add(u); continue; }
                if (u.IsTs) { if (u.Kind == "ts-top" && System.IO.Path.GetFileNameWithoutExtension(u.File) is "main" or "index") set.Add(u); continue; }   // 0.79A: 画面の入口
                if (entSyms.Contains(u.Name) || u.Name.EndsWith(".#ctor", StringComparison.Ordinal) || u.Name is "Main:startup" or "script" || u.Name.EndsWith("refresh", StringComparison.Ordinal))
                    set.Add(u);
            }
        }
        return entries;
    }

    public static Dictionary<string, VScenario> ScenarioViews(JsonNode index, Dictionary<string, VPoint> pts, Dictionary<(string, string), Dictionary<VUnit, string>> el,
        Dictionary<string, HashSet<VUnit>> entries, Dictionary<VUnit, HashSet<VUnit>> edges, IReadOnlyDictionary<VUnit, string?>? harness = null, IReadOnlyDictionary<VUnit, HashSet<VUnit>>? renderParents = null,
        IReadOnlyList<VUnit>? units = null)
    {
        var outViews = new Dictionary<string, VScenario>(StringComparer.Ordinal);
        var termOf = Arr(index["terminals"]).ToDictionary(t => S(t["name"]), StringComparer.Ordinal);
        foreach (var sc in Arr(index["scenarios"]))
        {
            var launched = Arr(sc["launch"]).Select(S).ToHashSet(StringComparer.Ordinal);
            var starts = new HashSet<VUnit>();
            foreach (var tn in launched) starts.UnionWith(entries.GetValueOrDefault(tn) ?? []);
            // 0.89A: データ源（adapter: http）の端末は、起動している間その URL を GET し続ける → その入口は動く
            foreach (var tn in launched)
                if (termOf.TryGetValue(tn, out var ht) && S(ht["adapter"]) == "http" && Sn(ht["http"]?["urlPath"]) is { } up)
                    starts.UnionWith(HttpCheckUnits(new JsonObject { ["method"] = "GET", ["urlPath"] = up }, units ?? []));
            var operated = new HashSet<(string, string, string)>();
            var reached = new HashSet<(string, string)>();
            foreach (var st in Arr(sc["steps"]))
            {
                foreach (var op in Arr(st["ops"]))
                {
                    operated.Add((S(st["on"]), S(op["element"]), S(op["kind"])));
                    starts.UnionWith((el.GetValueOrDefault((S(st["on"]), S(op["element"]))) ?? []).Keys);
                }
                if (st["check"]?["http"] is { } hc) starts.UnionWith(HttpCheckUnits(hc, units ?? []));   // 0.89A: 確認がサーバーの入口を動かす
                if (st["reach"] is { } r)
                {
                    reached.Add((S(r["terminal"]), S(r["state"])));
                    // 0.79A: 到達した状態で見る要素は表示されている → その要素に結び付く部品は動いた（条件つきで出す画面の部品が入る）
                    if (termOf.TryGetValue(S(r["terminal"]), out var rt))
                        foreach (var s in Arr(rt["states"]).Where(s => S(s["name"]) == S(r["state"])))
                            foreach (var e in Arr(s["elements"]).Select(S).Concat(Arr(r["expectKeys"]).Select(k => S(k).Split('.')[0])))
                                starts.UnionWith((el.GetValueOrDefault((S(r["terminal"]), e)) ?? []).Keys);
                }
            }
            bool explore = sc["explore"] is not null;
            if (explore)
                foreach (var tn in Arr(sc["explore"]!["terminals"]).Select(S))
                    if (termOf.TryGetValue(tn, out var tt))
                        foreach (var s in Arr(tt["states"])) foreach (var a in Arr(s["actions"])) foreach (var op in Arr(a["ops"]))
                        {
                            operated.Add((tn, S(op["element"]), S(op["kind"])));
                            starts.UnionWith((el.GetValueOrDefault((tn, S(op["element"]))) ?? []).Keys);
                        }
            var runs = Closure(starts, edges);
            // 0.79A: 出ている部品の外側（それを出す部品）も動いている。外側から辿れるものも足す（増えなくなるまで）
            if (renderParents is { Count: > 0 })
                for (int grown = 1; grown > 0;)
                {
                    var add = runs.SelectMany(u => renderParents.GetValueOrDefault(u) ?? []).Where(p => !runs.Contains(p)).ToList();
                    grown = add.Count;
                    if (grown > 0) runs.UnionWith(Closure(add, edges));
                }
            if (harness is { Count: > 0 })
            {
                // 道具モード: シナリオを流すと道具（実行・判定・エージェント）が動く。アダプタ別の部品は、その種類の端末を起動するときだけ
                var adapters = launched.Select(t => termOf.TryGetValue(t, out var tt) ? S(tt["adapter"]) : "").ToHashSet(StringComparer.Ordinal);
                runs.UnionWith(harness.Where(h => h.Value is null || adapters.Contains(h.Value)).Select(h => h.Key));
            }
            // 0.83A [仮案-69]: StateScope 1.61A の確認（check）。スクリプトの中身は静的に分からないので、そのシナリオが実行する部品すべてに結ぶ（推定）。
            // 確認のある シナリオは、実行する部品のどれを変えても「見る」側に入る（取りこぼしより流し過ぎ）。結び付きの根拠に「推定」と書く
            var checkKeys = new List<string>();
            foreach (var st in Arr(sc["steps"]))
                if (st["check"] is { } ck)
                {
                    // 0.89A [仮案-79]: HTTP の確認は、呼ぶ先のサーバーの入口が分かればそこだけに結ぶ。分からなければスクリプトと同じ（推定）
                    if (ck["http"] is { } hc)
                    {
                        var hp = new VPoint($"check:{S(sc["id"])}.{S(st["path"])}:{S(hc["method"])} {Uri.UnescapeDataString(S(hc["urlPath"]))}", "確認", "host");
                        var routes = HttpCheckUnits(hc, units ?? []);
                        foreach (var u in routes) hp.Units[u] = "HTTP の確認が呼ぶ入口（確実）";
                        if (routes.Count == 0) foreach (var u in runs) hp.Units[u] = "HTTP の確認（呼ぶ入口がソースに見つからない。推定: シナリオが実行する部品すべて）";
                        pts[hp.Key] = hp;
                        checkKeys.Add(hp.Key);
                        continue;
                    }
                    var key = $"check:{S(sc["id"])}.{S(st["path"])}:{S(ck["command"])}";
                    var cp = new VPoint(key, "確認", "host");
                    foreach (var u in runs) cp.Units[u] = $"スクリプトの確認 {S(ck["command"])}（推定: シナリオが実行する部品すべて）";
                    pts[key] = cp;
                    checkKeys.Add(key);
                }
            var observed = new HashSet<string>(checkKeys, StringComparer.Ordinal);
            foreach (var (k, p) in pts)
            {
                bool hitsRuns = p.Units.Keys.Any(runs.Contains);
                switch (p.Kind)
                {
                    case "状態" when reached.Contains((p.Terminal, k[(k.IndexOf('.') + 1)..])): observed.Add(k); break;
                    case "操作":
                    {
                        var rest = k[(k.IndexOf(':') + 1)..];
                        var term = rest[..rest.IndexOf(':')];
                        var eo = rest[(rest.IndexOf(':') + 1)..];
                        var dot = eo.LastIndexOf('.');
                        if (operated.Contains((term, eo[..dot], eo[(dot + 1)..]))) observed.Add(k);
                        break;
                    }
                    case "出来事" when launched.Contains(p.Terminal) && hitsRuns: observed.Add(k); break;
                    case "制約":
                    {
                        var c = p.Constraint!;
                        var w = c["when"]!;
                        if (!launched.Contains(S(c["then"]?["terminal"])) || !launched.Contains(S(w["terminal"]))) break;
                        if (Sn(w["enters"]) is { } enters && reached.Contains((S(w["terminal"]), enters))) observed.Add(k);
                        else if (Sn(w["event"]) is { } e && (pts.GetValueOrDefault($"event:{S(w["terminal"])}.{e}")?.Units.Keys.Any(runs.Contains) ?? false)) observed.Add(k);
                        else if ((w["changes"] is not null || w["adds"] is not null || w["removes"] is not null) && hitsRuns) observed.Add(k);
                        break;
                    }
                    case NeverPoint when hitsRuns && NeverTerminals(p.Agreement!).All(launched.Contains): observed.Add(k); break;
                    case "一致" when hitsRuns && Arr(p.Agreement!["refs"]).Select(S).All(r => launched.Contains(r.Split('.')[0])): observed.Add(k); break;
                    default:
                        if (p.Always && launched.Contains(p.Terminal)) observed.Add(k);
                        break;
                }
            }
            var id = S(sc["id"]);
            var features = new HashSet<string>(StringComparer.Ordinal);
            foreach (var st in Arr(sc["steps"]))
            {
                if (Sn(st["reach"]?["giveUpAfter"]) is not null) features.Add("giveUpAfter");
                if (Sn(st["fault"]) is not null) features.Add("fault");
                if (st["probe"] is not null) features.Add("probe");
                if (st["sync"] is not null) features.Add("sync");
                if (Sn(st["onlyIn"]) is not null) features.Add("onlyIn");
            }
            if (explore) features.Add("explore");
            outViews[id] = new VScenario(id, launched.Order(StringComparer.Ordinal).ToList(), runs, observed, explore, sc["skip"] is JsonValue sk && sk.TryGetValue<bool>(out var skv) && skv, features);
        }
        return outViews;
    }

    /// <summary>索引・解析・ソースから照合の材料を組み立てる。</summary>
    /// <param name="harnessDirs">0.69A（道具モード）: 試験する側の道具のプロジェクトのフォルダ（例 src/StateScope.Host）。照合の対象のソースが StateScope 自身のとき。</param>
    public static VerifyModel Build(JsonNode index, AnalysisGraph graph, VerifySource src, IReadOnlyList<string>? harnessDirs = null)
    {
        if (S(index["format"]) != IndexFormat) throw new FormatException($"StateScope の定義の索引（{IndexFormat}）ではありません: format={Sn(index["format"]) ?? "(なし)"}");
        var units = LoadUnits(graph, src);
        var lines = src.Files;
        var others = OtherLanguageUnits(lines);   // 0.85A
        var elementNames = Arr(index["terminals"]).SelectMany(t => Arr(t["elements"])).Select(e => Sn(e["id"]) ?? S(e["key"])).ToHashSet(StringComparer.Ordinal);
        var (edges, why) = BuildEdges(graph, units, lines, elementNames);
        var tdirs = TerminalDirs(index, src);
        var el = LinkElements(index, units, lines, tdirs);
        var ev = LinkEvents(index, units, lines, tdirs);
        var data = LinkData(index, units);
        var pts = BuildPoints(index, el, ev, data);
        var entries = EntryUnits(index, units, tdirs, graph);
        var harness = HarnessUnits(units, harnessDirs ?? [], Arr(index["terminals"]).Select(t => S(t["adapter"])).Distinct().ToList());
        var views = ScenarioViews(index, pts, el, entries, edges, harness, TsRenderParents(units, lines), units);

        // 統計（試作と同じ数え方: 写しの端末〔like〕の要素は数えない、禁止・ダイアログの扱いは結び付きが無くても見る確認点として数える）
        var allElements = Arr(index["terminals"]).Where(t => Sn(t["like"]) is null).SelectMany(t => Arr(t["elements"]).Select(e => (S(t["name"]), S(e["key"])))).ToList();
        var allEvents = Arr(index["terminals"]).SelectMany(t => Arr(t["events"]).Select(e => (S(t["name"]), S(e["name"])))).ToList();
        var linked = allElements.Where(k => el.ContainsKey(k) && el[k].Count > 0).ToList();
        var crossKinds = why.Values.Distinct().Order(StringComparer.Ordinal).ToList();
        var stats = new VerifyStats(units.Count, edges.Values.Sum(v => v.Count), crossKinds.Count, crossKinds,
            allElements.Count, linked.Count, linked.Count(k => el[k].Values.Any(w => w.Contains("確実", StringComparison.Ordinal))),
            allEvents.Count, allEvents.Count(k => ev.ContainsKey(k) && ev[k].Count > 0),
            pts.Count, pts.Values.Count(p => p.Units.Count > 0 || p.Always),
            pts.Values.Where(p => p.Units.Count > 0 || p.Always).GroupBy(p => p.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count()),
            allElements.Where(k => !linked.Contains(k)).Select(k => $"{k.Item1}.{k.Item2}").Order(StringComparer.Ordinal).ToList());
        return new VerifyModel { Harness = harness, Units = units, Edges = edges, EdgeWhy = why, Points = pts, Scenarios = views, Entries = entries, ElementLinks = el, Stats = stats, Lines = lines,
            TerminalDirs = [.. tdirs.Values.OfType<string>().Distinct(StringComparer.Ordinal)], UnlocatedTerminals = UnlocatedTerminals(index, tdirs), FunctionlessCs = src.FunctionlessCs ?? new HashSet<string>(),
            Tests = ComputeTestReach(units, edges, why, lines), OtherUnits = others, CrossLinks = CrossLanguageLinks(units, others, lines) };
    }

    /// <summary>
    /// 0.69A（道具モード）[仮案-53]: 道具のフォルダの部品。ファイル名が「&lt;アダプタ&gt;Adapter」（UiaAdapter・WebAdapter など、索引の端末のアダプタの名前）なら
    /// そのアダプタの端末を起動するシナリオだけで動く、ほかはどのシナリオでも動く。
    /// </summary>
    /// <summary>道具の機能 → 行に出る名前（C# の型の名前・記録の名前）[仮案-53]。</summary>
    static readonly (string Feature, Regex Rx)[] FeatureTokens =
    [
        ("giveUpAfter", new Regex(@"GiveUpAfter|giveUpAfter|reach\.giveup", RegexOptions.Compiled)),
        ("fault", new Regex(@"\bFault|\.Restart\b|\.Kill\b|""fault""", RegexOptions.Compiled)),
        ("probe", new Regex(@"\.Probe\b|Do\.Probe|ProbeCommand", RegexOptions.Compiled)),
        ("sync", new Regex(@"\.Sync\b|SyncAt|syncAt", RegexOptions.Compiled)),
        ("onlyIn", new Regex(@"OnlyIn", RegexOptions.Compiled)),
        ("explore", new Regex(@"\bExplore", RegexOptions.Compiled)),
    ];

    /// <summary>"file:line" を分ける（Windows のドライブ名などに備えて最後の ':' で）。</summary>
    static (string File, int Line)? ParseAt(string fl)
    {
        var i = fl.LastIndexOf(':');
        return i > 0 && int.TryParse(fl[(i + 1)..], out var line) ? (fl[..i], line) : null;
    }

    /// <summary>ふるまいを持たない行: 空行・括弧や区切りだけの行・注釈だけの行。機能で絞る判定（0.70A）と、ファイルの残りの変更の数え方（0.82A）で数えない。</summary>
    public static bool Neutral(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("/*", StringComparison.Ordinal) || t == "*" || t.StartsWith("* ", StringComparison.Ordinal)
            || t.StartsWith("*/", StringComparison.Ordinal)) return true;
        return t.All(ch => ch is '{' or '}' or '(' or ')' or '[' or ']' or ';' or ',' or ' ' or '\t');
    }

    public static Dictionary<VUnit, string?> HarnessUnits(IReadOnlyList<VUnit> units, IReadOnlyList<string> dirs, IReadOnlyList<string> adapters)
    {
        var outUnits = new Dictionary<VUnit, string?>();
        foreach (var u in units)
        {
            if (!dirs.Any(d => u.File.StartsWith(d.TrimEnd('/') + "/", StringComparison.Ordinal))) continue;
            var file = Path.GetFileNameWithoutExtension(u.File);
            outUnits[u] = adapters.FirstOrDefault(a => a.Length > 0 && file.StartsWith(a + "Adapter", StringComparison.OrdinalIgnoreCase)
                || file.StartsWith(a + "Bus", StringComparison.OrdinalIgnoreCase));
        }
        return outUnits;
    }

    // ---------------------------------------------------------------- 5. 実行の記録

    /// <summary>
    /// 実行の記録（runs/ の各フォルダの verdicts.json と coverage.json）→ シナリオの最新の実行。値は読まない。
    /// 状態は coverage.json の scenarios（StateScope 1.55A）から。無い古い記録は、1 シナリオだけの実行なら実行全体の数を割り当てる。
    /// </summary>
    public static Dictionary<string, RunSummary> ReadRuns(IEnumerable<(string Run, string VerdictsJson, string? CoverageJson)> runs)
    {
        var outRuns = new Dictionary<string, RunSummary>(StringComparer.Ordinal);
        var history = new Dictionary<string, List<RunRecord>>(StringComparer.Ordinal);   // 0.87A: シナリオごとの全部の実行（古い順）
        foreach (var (run, vj, cj) in runs.OrderBy(r => r.Run, StringComparer.Ordinal))
        {
            var v = JsonNode.Parse(vj);
            var cov = cj is null ? null : JsonNode.Parse(cj);
            var scen = Arr(v?["scenarios"]).ToList();
            foreach (var s in scen)
            {
                var sid = S(s["id"]);
                var visited = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (c, n) in s["constraintTriggers"] as JsonObject ?? []) if (n?.GetValue<int>() > 0) visited.Add($"constraint:{c}");
                bool known = false;
                if (cov?["scenarios"]?[sid] is JsonObject per)
                {
                    foreach (var (k, n) in per["states"] as JsonObject ?? []) if (n?.GetValue<int>() > 0) visited.Add($"state:{k}");
                    foreach (var (k, n) in per["constraints"] as JsonObject ?? []) if (n?.GetValue<int>() > 0) visited.Add($"constraint:{k}");
                    foreach (var (k, n) in per["events"] as JsonObject ?? []) if (n?.GetValue<int>() > 0) visited.Add($"event:{k}");
                    known = true;
                }
                else if (cov?["terminals"] is JsonObject terms && scen.Count == 1)
                {
                    foreach (var (t, tc) in terms) foreach (var (st, n) in tc?["states"] as JsonObject ?? []) if (n?.GetValue<int>() > 0) visited.Add($"state:{t}.{st}");
                    known = true;
                }
                var rec = new RunRecord(run, Sn(s["verdict"]) ?? "", Sn(s["start"]) ?? "");
                (history.TryGetValue(sid, out var h) ? h : history[sid] = []).Add(rec);
                outRuns[sid] = new RunSummary(run, rec.Verdict, rec.Start, visited, known, history[sid]);
            }
        }
        return outRuns;
    }

    // ---------------------------------------------------------------- 6. 変更と過不足

    public static VerifyAssessment Assess(VerifyModel m, VerifyChange ch, IReadOnlyDictionary<string, RunSummary> runs)
    {
        var byId = m.Units.GroupBy(u => u.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var c = new HashSet<VUnit>(ch.Units.Where(byId.ContainsKey).Select(id => byId[id]));
        if (ch.Fuzzy)
            foreach (var r in ch.Units.Where(r => r.Contains('|')))
            {
                var f = r[..r.IndexOf('|')]; var fn = r[(r.IndexOf('|') + 1)..];
                c.UnionWith(m.Units.Where(u => u.File == f && (Last(u) == fn || (u.Name.EndsWith(".#ctor", StringComparison.Ordinal) && u.Name.Split('.')[0] == fn))));
            }
        var named = new HashSet<VUnit>(c);
        // 0.70A: 行で分かった部品ごとに、変えた所（今の行。書き換えならその前の姿も同じ所に。消しただけの行は 1 行ずつ）の文字列を持つ。道具の変更を機能で絞るのに使う
        var spots = new Dictionary<VUnit, Dictionary<string, List<string>>>();
        void Spot(VUnit u, string key, string text) =>
            ((spots.TryGetValue(u, out var g) ? g : spots[u] = new(StringComparer.Ordinal)).TryGetValue(key, out var l) ? l : spots[u][key] = []).Add(text);
        // 0.85A: 他の言語の関数（ID か、当たる行で指したもの）。照合の辺には入れず、言語の境目の見直しにだけ使う
        var otherChanged = new HashSet<VUnit>(m.OtherUnits.Where(u => ch.Units.Contains(u.Id, StringComparer.Ordinal)));
        foreach (var fl in ch.Lines ?? [])
            if (ParseAt(fl) is { } ot && UnitAt(m.Units, m.Lines, ot.File, ot.Line) is null && m.OtherUnits.FirstOrDefault(x => x.File == ot.File && x.Start <= ot.Line && ot.Line <= x.End) is { } ou)
                otherChanged.Add(ou);
            else if (ParseAt(fl) is { } at && UnitAt(m.Units, m.Lines, at.File, at.Line) is { } u)
            {
                var text = m.Lines.TryGetValue(at.File, out var tx) && at.Line >= 1 && at.Line <= tx.Length ? tx[at.Line - 1] : "";
                if (InertTopLine(u, text)) continue;   // 0.82A: ファイルの残りの空行・注釈・import は数えない（CLI が件数を出す）
                c.Add(u);
                Spot(u, fl, text);
            }
        var removedNo = 0;
        foreach (var rm in ch.Removed ?? [])
        {
            removedNo++;
            if (ParseAt(rm.At) is { } at && UnitAt(m.Units, m.Lines, at.File, at.Line) is { } u && !InertTopLine(u, rm.Text)) { c.Add(u); Spot(u, rm.Paired ? rm.At : $"-{removedNo}", rm.Text); }
        }
        var entriesAll = m.Entries.Values.SelectMany(x => x).ToHashSet();
        var callers = Closure(c, Reverse(m.Edges), entriesAll);
        callers.ExceptWith(entriesAll.Except(c));
        var forward = Closure(c, m.Edges);
        var a = new HashSet<VUnit>(c); a.UnionWith(callers); a.UnionWith(forward);
        var affected = m.Points.Where(p => p.Value.Units.Keys.Any(a.Contains)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var (k, p) in m.Points.Where(p => p.Value.Kind == "制約"))
            foreach (var side in new[] { p.Constraint!["when"], p.Constraint!["then"] })
                if (Sn(side?["event"]) is { } e && affected.Contains($"event:{S(side!["terminal"])}.{e}")) affected.Add(k);
        var direct = m.Points.Where(p => p.Value.Units.Keys.Any(c.Contains)).Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        bool toolChange = c.Any(m.Harness.ContainsKey);
        var findings = new List<VerifyFinding>();
        // 0.69A（道具モード）[仮案-53]: 道具の変更が行で分かり、その行が機能（giveUpAfter・故障・プローブの命令・同時の操作・onlyIn・探索）に触れていれば、
        // その機能を使うシナリオだけに絞る（StateScope 1.60A の索引の giveUpAfter から）。
        // 0.70A [仮案-54]: 部品ごとに決める（差分は機能に触れない行も混ぜる）: 道具の部品で、名前でなく行だけで分かり、空行・括弧・注釈を除いた
        // 変えた所（書き換えは前後の姿、消した行も）の全部がどれかの機能に触れるときだけ絞る。1 か所でも触れない所があれば、その部品は絞らない（取りこぼしより流し過ぎ）
        var executes = new HashSet<string>(StringComparer.Ordinal);
        var gatedFeatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in c)
        {
            var runsU = m.Scenarios.Where(s => s.Value.Runs.Contains(u)).Select(s => s.Key).ToList();
            if (m.Harness.ContainsKey(u) && !named.Contains(u) && spots.TryGetValue(u, out var us))
            {
                // 変えた所ごとに、空行・括弧・注釈を除いた文字列のどれかが触れる機能（書き換えは前後どちらかが触れれば触れる）
                var perSpot = us.Values.Select(texts => texts.Where(t => !Neutral(t)).ToList()).Where(t => t.Count > 0)
                    .Select(texts => FeatureTokens.Where(x => texts.Any(x.Rx.IsMatch)).Select(x => x.Feature).ToList()).ToList();
                if (perSpot.Count > 0 && perSpot.All(f => f.Count > 0))
                {
                    var features = perSpot.SelectMany(f => f).ToHashSet(StringComparer.Ordinal);
                    runsU = runsU.Where(s => m.Scenarios[s].Features?.Overlaps(features) == true).ToList();
                    gatedFeatures.UnionWith(features);
                }
            }
            executes.UnionWith(runsU);
        }
        if (gatedFeatures.Count > 0 && !executes.Any(s => m.Scenarios[s].Features?.Overlaps(gatedFeatures) == true))
            findings.Add(new("機能を使うシナリオなし", null, null, $"変えた行が触れる機能（{string.Join("・", gatedFeatures.Order(StringComparer.Ordinal))}）を使うシナリオが無い"));
        if (toolChange)
            // 道具の変更は、それを動かすシナリオ（機能で絞った後）の判定のどれにも効きうる: そのシナリオが見る確認点を全部「影響する」に
            // （絞る前のシナリオの確認点を入れると、外したシナリオだけが見る確認点が「シナリオなし」に並ぶ。0.69A の見直しで直した）
            foreach (var s in executes) affected.UnionWith(m.Scenarios[s].Observed);
        // 0.90A [仮案-80]: 読めない・結び付けられない変更は「無い」と言わず、判断できないとして全シナリオを勧める
        var undecided = UndecidedReasons(m, ch, c, otherChanged, affected.Count > 0 || executes.Count > 0);
        // 結び付きが 1 つも無いのが判断できないためなら、「確認点なし」「実行するシナリオなし」（= 確認が足りない）とは言わない
        bool unlinkable = undecided.Count > 0 && affected.Count == 0 && executes.Count == 0;
        if (affected.Count == 0 && !unlinkable) findings.Insert(0, new("確認点なし", null, null, "変えた部品・その呼び出し元・通知先のどれにも確認点が結び付かない"));
        else if (affected.Count > 0 && direct.Count == 0 && !toolChange) findings.Insert(0, new("確認点なし（直接）", null, null, "変えた部品に直接結び付く確認点は無い（呼び出し元・通知先の確認点で間接に見る）"));
        if (c.Count > 0 && executes.Count == 0 && !unlinkable) findings.Add(new("実行するシナリオなし", null, null, "変えた部品を実行するシナリオが無い（定義に端末が無い・操作がその処理に届かない）"));
        findings.InsertRange(0, undecided.Select(r => new VerifyFinding(UndecidedKind, null, null, r)));
        if (TestReachFinding(m.Tests, c, m.Lines) is { } tf) findings.Add(tf);   // 0.84A
        if (CrossLangFinding(m, c.Concat(otherChanged)) is { } xf) findings.Add(xf);   // 0.85A
        var observing = executes.Where(s => m.Scenarios[s].Observed.Overlaps(affected)).ToList();
        // 0.67A（改善のサイクル）: 定義で skip の シナリオ（探索など）は通常の実行で流れないので、流すシナリオに入れず手で流す候補として別に出す
        var manualOnly = observing.Where(s => m.Scenarios[s].Skip).Order(StringComparer.Ordinal).ToList();
        var plan = observing.Where(s => !m.Scenarios[s].Skip).Order(StringComparer.Ordinal).ToList();
        var runsOnly = executes.Except(observing).Order(StringComparer.Ordinal).ToList();
        var covered = plan.SelectMany(s => m.Scenarios[s].Observed.Where(affected.Contains)).ToHashSet(StringComparer.Ordinal);
        foreach (var k in affected.Except(covered).Order(StringComparer.Ordinal))
            if (m.Points[k].Kind is "状態" or "制約" or "出来事" or "一致" or NeverPoint)
                findings.Add(new("シナリオなし", k, null, "影響する確認点を、変更を実行するどのシナリオも見ない"));
        foreach (var s in plan)
        {
            if (!runs.TryGetValue(s, out var r)) { findings.Add(new("実行の記録なし", null, s, "このシナリオの実行の記録が無い")); continue; }
            if (ch.At is { } at && string.CompareOrdinal(r.Start.Length >= at.Length ? r.Start[..at.Length] : r.Start, at) < 0)
                findings.Add(new("古い", null, s, $"最後の実行 {r.Run}（{(r.Start.Length >= 10 ? r.Start[..10] : r.Start)}）が変更（{at}）より前"));
            if (r.Verdict != "pass") findings.Add(new("通っていない", null, s, $"最後の実行 {r.Run} の判定 {r.Verdict}"));
            if (FlakyFinding(runs, s, ch.At) is { } ff) findings.Add(ff);   // 0.87A [仮案-75]
            var kinds = r.StatesKnown ? new[] { "state:", "constraint:" } : ["constraint:"];
            var miss = m.Scenarios[s].Observed.Where(k => affected.Contains(k) && kinds.Any(p => k.StartsWith(p, StringComparison.Ordinal)) && !r.Visited.Contains(k)).Order(StringComparer.Ordinal).ToList();
            if (miss.Count > 0) findings.Add(new("通っていない（確認点）", null, s, string.Join(", ", miss.Take(6))));
        }
        findings.AddRange(TimingFindings(m, c.Concat(otherChanged), plan, runs, ch.At));   // 0.87A [仮案-75]・[仮案-76]
        IReadOnlyList<string>? fallback = undecided.Count == 0 ? null : [.. m.Scenarios.Where(s => !s.Value.Skip).Select(s => s.Key).Order(StringComparer.Ordinal)];
        var excess = fallback is not null ? [] : m.Scenarios.Keys.Except(plan).Except(manualOnly).Order(StringComparer.Ordinal).ToList();
        var need = new HashSet<string>(covered, StringComparer.Ordinal);
        var cover = new List<string>();
        while (need.Count > 0)
        {
            var best = plan.OrderByDescending(s => m.Scenarios[s].Observed.Count(need.Contains)).ThenBy(s => s, StringComparer.Ordinal).First();
            var gain = m.Scenarios[best].Observed.Where(need.Contains).ToList();
            if (gain.Count == 0) break;
            cover.Add(best);
            need.ExceptWith(gain);
        }
        return new VerifyAssessment(ch.Key, ch.Title, c.Select(u => u.Id).Order(StringComparer.Ordinal).ToList(), a.Count, affected.Order(StringComparer.Ordinal).ToList(),
            direct.Order(StringComparer.Ordinal).ToList(), plan, cover, runsOnly, excess, findings, manualOnly, fallback);
    }
}
