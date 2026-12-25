using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

// 0.79A（拡張サイクルの段 B の入口、[仮案-65]）: TypeScript / TSX の画面（WebView2 の中の React）と、画面からの要求（ブリッジ）の受け口。
// SprintEye 自身（画面の id は tsx、処理は C#）を照合の題材にするための追加。規則はすべて文字の上の推定（解析の記号ではない）。
//  - ts の部品: function X( / const X = (...) => の宣言から括弧の対応まで（入れ子も部品。行を含む一番小さい部品が変更の部品）。ファイルの残り = 「module」
//  - 要求の受け口: C# の b.Register<…>("x.y", …) の行から次の Register の行まで = 部品「Bridge:x.y」（cs-reg）
//  - 辺: ts の中の 'x.y'（登録された要求の名前）→ Bridge:x.y、<Name（JSX）・Name( → ts の部品、Bridge の中の Type.Method( → C# の Type.Method
public static partial class VerifyEngine
{
    [GeneratedRegex(@"^\s*(?:export\s+)?(?:default\s+)?(?:async\s+)?function\s+(\w+)\s*[<(]")] private static partial Regex TsFunction();
    [GeneratedRegex(@"^\s*(?:export\s+)?const\s+(\w+)\s*=\s*(?:async\s*)?(?:\([^)]*\)|\w+)\s*(?::\s*[^=]+)?=>")] private static partial Regex TsArrow();
    [GeneratedRegex("\\.Register<[^(]*>\\(\"([\\w.]+)\"")] private static partial Regex BridgeRegister();
    [GeneratedRegex(@"['""`]([a-z][a-z_]*\.[a-z][a-z_]*)['""`]")] private static partial Regex TsRequestName();
    [GeneratedRegex(@"<([A-Z]\w*)[\s/>]")] private static partial Regex JsxTag();
    [GeneratedRegex(@"\b([A-Z]\w*)\.([A-Z]\w*)\s*\(")] private static partial Regex QualifiedCall();
    [GeneratedRegex(@"\bon[A-Z]\w*=\{(\w+)\}")] private static partial Regex TsHandlerAttr();
    [GeneratedRegex(@"['`]([\w-]+-)['`]\s*\+|`([\w-]+-)\$\{")] private static partial Regex TsIdPrefix();
    [GeneratedRegex(@"import\s+(?:type\s+)?(?:(\w+)\s*,?\s*)?(?:\{([^}]*)\})?\s*from\s*['""](\.[^'""]+)['""]")] private static partial Regex TsImport();
    [GeneratedRegex(@"'(?:[^'\\]|\\.)*'|""(?:[^""\\]|\\.)*""")] private static partial Regex TsQuoted();
    [GeneratedRegex(@"\bon[A-Z]\w*=\{(?=\s*(?:async\s*)?\([^()]*\)\s*=>|\s*(?:async\s+)?\w+\s*=>)")] private static partial Regex TsInlineHandler();
    [GeneratedRegex(@"(?<![\w-])id=[""{']")] private static partial Regex TsHasId();
    // 0.91A: フック（use で始まる関数）の中の const x = useCallback(… と、フックの戻り値を名前で受ける所 const { a, b: c } = useX(
    [GeneratedRegex(@"^\s*const\s+(\w+)\s*=\s*useCallback\(")] private static partial Regex TsCallback();
    [GeneratedRegex(@"^\s*const\s*\{([^{}]*)\}\s*=\s*(use[A-Z]\w*)\s*\(")] private static partial Regex TsHookNames();
    // 0.82A: 要素の id を属性として書いた所（id="x"・id={'x'}・id: 'x'・testid・data-testid・id={c ? 'x' : 'y'} の両方）
    [GeneratedRegex(@"(?:\bid|testid)\s*=\s*\{?\s*$|\bid\s*:\s*$|\bid\s*=\s*\{[^}]*[?:]\s*$")] private static partial Regex TsIdAttrHead();

    [GeneratedRegex(@"^\s*import\s.*\bfrom\s*['""]")] private static partial Regex TsImportLine();

    /// <summary>
    /// 0.82A [仮案-68]: ts のファイルの残り（module）に落ちた行のうち、実行のふるまいを持たない行（空行・注釈・括弧だけ・<c>import … from</c> の 1 行）。
    /// 変更として数えない: どの画面も使う関数の入れ物（model.ts）では、残りの変更が全シナリオに届く（0.81A は import の 1 行と注釈で 14/14 本）。
    /// 取り込んだ名前を使う行は、その部品の変更として数える。行をまたぐ import の 2 行目以降は数える（割り切り）。
    /// </summary>
    public static bool InertTopLine(VUnit u, string text) => u.Kind == "ts-top" && (Neutral(text) || TsImportLine().IsMatch(text));

    /// <summary>0.82A [仮案-68]: tsx の行で、要素の id が属性として書かれているか（文字列の前が id= など）。</summary>
    internal static bool TsIdAttr(string line, string key)
    {
        foreach (var lit in new[] { $"\"{key}\"", $"'{key}'" })
            for (int k = line.IndexOf(lit, StringComparison.Ordinal); k >= 0; k = line.IndexOf(lit, k + 1, StringComparison.Ordinal))
                if (TsIdAttrHead().IsMatch(line[..k])) return true;
        return false;
    }

    /// <summary>ファイルごとの「別のファイルから取り込んだ名前 → そのファイル」（相対の import だけ。型だけの import も含む）。</summary>
    static Dictionary<string, Dictionary<string, string>> TsImports(IEnumerable<string> tsFiles, IReadOnlyDictionary<string, string[]> lines)
    {
        var all = tsFiles.ToHashSet(StringComparer.Ordinal);
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var f in all)
        {
            var map = result[f] = new(StringComparer.Ordinal);
            var dir = f.Contains('/') ? f[..f.LastIndexOf('/')] : "";
            foreach (Match m in TsImport().Matches(string.Join("\n", lines[f])))
            {
                var parts = new List<string>();
                foreach (var seg in (dir.Length > 0 ? dir + "/" + m.Groups[3].Value : m.Groups[3].Value).Split('/'))
                    if (seg == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
                    else if (seg is not ("." or "")) parts.Add(seg);
                var path = string.Join("/", parts);
                var target = new[] { path, path + ".ts", path + ".tsx", path + "/index.ts", path + "/index.tsx" }.FirstOrDefault(all.Contains);
                if (target is null) continue;
                if (m.Groups[1].Success) map[m.Groups[1].Value] = target;
                foreach (var n in m.Groups[2].Value.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
                {
                    var local = n.Contains(" as ", StringComparison.Ordinal) ? n[(n.IndexOf(" as ", StringComparison.Ordinal) + 4)..].Trim() : n;
                    map[local.StartsWith("type ", StringComparison.Ordinal) ? local[5..].Trim() : local] = target;
                }
            }
        }
        return result;
    }

    static bool IsTsFile(string f) => f.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ts", StringComparison.OrdinalIgnoreCase);

    /// <summary>ts・tsx のファイルの部品（関数・矢印関数の定数、入れ子も）と、ファイルの残り（module）。</summary>
    static void AddTsUnits(List<VUnit> units, VerifySource src, IReadOnlyCollection<string> projects)
    {
        foreach (var (rel, text) in src.Files.Where(p => IsTsFile(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            for (int i = 1; i <= text.Length; i++)
            {
                var l = text[i - 1];
                var m = TsFunction().Match(l);
                if (!m.Success) m = TsArrow().Match(l);
                if (!m.Success) continue;
                int depth = 0, j;
                for (j = i; j <= text.Length; j++)
                {
                    depth += BracketDelta(text[j - 1]);   // 0.82A: 文字列・コメントの中の括弧は数えない
                    if (depth <= 0) break;
                }
                units.Add(new VUnit(rel, m.Groups[1].Value, i, Math.Min(j, text.Length), l.Length - l.TrimStart().Length == 0 ? "ts" : "ts-in", ProjectDirOf(rel, projects)));
            }
            // 0.91A [仮案-82]: フックの中のコールバックは別の部品（呼ばれたときだけ動く。フックを使う画面を出しただけでは動かない）
            foreach (var hook in units.Where(u => u.File == rel && IsHook(u)).ToList())
                for (int i = hook.Start + 1; i <= hook.End && i <= text.Length; i++)
                {
                    if (TsCallback().Match(text[i - 1]) is not { Success: true } m) continue;
                    int depth = 0, j;
                    for (j = i; j <= hook.End; j++) { depth += BracketDelta(text[j - 1]); if (depth <= 0) break; }
                    var end = Math.Min(j, hook.End - 1);
                    if (end < i || units.Any(v => v.File == rel && v.Kind == "ts-in" && v.Start == i)) continue;
                    units.Add(new VUnit(rel, m.Groups[1].Value, i, end, "ts-in", hook.Dir));
                    i = end;
                }
            units.Add(new VUnit(rel, "module", 1, text.Length, "ts-top", ProjectDirOf(rel, projects)));
        }
    }

    /// <summary>C# の b.Register&lt;…&gt;("x.y", …) の行から、次の Register の行の前まで（その行を含む関数の中で）= 部品 Bridge:x.y。</summary>
    static void AddBridgeUnits(List<VUnit> units, VerifySource src)
    {
        foreach (var parent in units.Where(u => u.Kind == "cs").ToList())
        {
            if (!src.Files.TryGetValue(parent.File, out var text)) continue;
            var heads = new List<(int Line, string Name)>();
            for (int i = parent.Start; i <= parent.End && i <= text.Length; i++)
                if (BridgeRegister().Match(text[i - 1]) is { Success: true } m) heads.Add((i, m.Groups[1].Value));
            for (int k = 0; k < heads.Count; k++)
            {
                // Register( の括弧が閉じる行まで（次の Register の前のコメント・空行は含めない）。閉じなければ次の Register の前まで
                int limit = k + 1 < heads.Count ? heads[k + 1].Line - 1 : parent.End - 1;
                int end = limit, depth = 0;
                for (int i = heads[k].Line; i <= limit && i <= text.Length; i++)
                {
                    var l = text[i - 1];
                    int from = i == heads[k].Line ? l.IndexOf(".Register<", StringComparison.Ordinal) : 0;
                    depth += BracketDelta(l[from..], "(", ")");   // 0.82A: 文字列・コメントの中の括弧は数えない
                    if (depth <= 0) { end = i; break; }
                }
                units.Add(new VUnit(parent.File, "Bridge:" + heads[k].Name, heads[k].Line, Math.Max(heads[k].Line, end), "cs-reg", parent.Dir));
            }
        }
    }

    /// <summary>部品の本文から除く入れ子の範囲（module・Register を持つ関数・ts の部品の中の入れ子の部品）。</summary>
    static List<(int Start, int End)>? Inner(VUnit u, IReadOnlyList<VUnit> units) => u.Kind switch
    {
        "js-top" => units.Where(v => v.File == u.File && v.Kind == "js").Select(v => (v.Start, v.End)).ToList(),
        "ts-top" => units.Where(v => v.File == u.File && v.Kind is "ts" or "ts-in").Select(v => (v.Start, v.End)).ToList(),
        "ts" or "ts-in" => units.Where(v => v.File == u.File && v.Kind is "ts" or "ts-in" && v != u && u.Start <= v.Start && v.End <= u.End).Select(v => (v.Start, v.End)).ToList(),
        "cs" => units.Where(v => v.File == u.File && v.Kind == "cs-reg" && u.Start <= v.Start && v.End <= u.End).Select(v => (v.Start, v.End)).ToList() is { Count: > 0 } r ? r : null,
        _ => null,
    };

    /// <summary>行の中の、その場に書いたイベントの処理（<c>onClick={() => save()}</c>）の範囲。この行で閉じないものは返さない（多めに数える側）。</summary>
    static List<(int Start, int End)> InlineHandlers(string line)
    {
        var spans = new List<(int, int)>();
        foreach (Match m in TsInlineHandler().Matches(line))
        {
            int open = line.IndexOf('{', m.Index);
            for (int i = open + 1; i < line.Length; i++)
                if (line[i] == '}' && BracketDelta(line[open..(i + 1)]) == 0) { spans.Add((open, i)); break; }
        }
        return spans;
    }

    /// <summary>同じファイルの部品 v の名前が u から見えるか: 最上位の部品はどこからでも、入れ子の処理は同じ最上位の部品の中からだけ（別の部品の同名の処理と取り違えない）。</summary>
    static bool InScope(VUnit u, VUnit v, IReadOnlyList<VUnit> ts) =>
        v.Kind == "ts" || ts.Any(o => o.Kind == "ts" && o.File == v.File && o.Start <= v.Start && v.End <= o.End && o.Start <= u.Start && u.End <= o.End);

    static bool IsHook(VUnit u) => u.Kind == "ts" && u.Name.Length > 3 && u.Name.StartsWith("use", StringComparison.Ordinal) && char.IsUpper(u.Name[3]);

    /// <summary>
    /// 0.91A [仮案-82]: フックの中のコールバックへの辺。コールバックは呼ばれたときだけ動くので、フックを使う部品ではなく、受け取った名前を使う部品（保存の処理など）から引く。
    /// 名前で受け取っていない使い方（<c>const q = useQuery()</c>・<c>...rest</c>・複数行）では、いつ呼ぶか分からないので、フックを使う部品から引く（多めに数える側に倒す）。
    /// フックの中で呼ぶ・渡す（<c>useEffect(run)</c>）なら、フックを使えば動くので、フックから引く。
    /// </summary>
    static void AddHookEdges(IReadOnlyList<VUnit> units, List<VUnit> ts, IReadOnlyDictionary<string, string[]> lines, Dictionary<string, Dictionary<string, string>> imports, Dictionary<VUnit, HashSet<VUnit>> edges)
    {
        static bool Mentions(string line, string name) => Regex.IsMatch(TsQuoted().Replace(line, "''"), $@"(?<![\w.'""`]){Regex.Escape(name)}(?![\w'""`:])");
        foreach (var hook in ts.Where(IsHook))
        {
            var inner = ts.Where(v => v.Kind == "ts-in" && v.File == hook.File && v != hook && hook.Start < v.Start && v.End <= hook.End && TsCallback().IsMatch(lines[v.File][v.Start - 1])).ToList();
            if (inner.Count == 0) continue;
            foreach (var cb in inner)
                if (Body(hook, lines, units).Any(b => !b.Text.TrimStart().StartsWith("return ", StringComparison.Ordinal) && Mentions(b.Text, cb.Name))) Add(edges, hook, cb);
            var use = new Regex($@"\b{Regex.Escape(hook.Name)}\s*[<(]");
            foreach (var user in ts.Where(v => v != hook && (v.File == hook.File || imports.GetValueOrDefault(v.File)?.GetValueOrDefault(hook.Name) == hook.File)))
                foreach (var (no, l) in Body(user, lines, units).ToList())
                {
                    if (!use.IsMatch(l) || TsFunction().Match(l) is { Success: true } f && f.Groups[1].Value == hook.Name) continue;
                    var named = TsHookNames().Match(l);
                    var known = named.Success && named.Groups[2].Value == hook.Name && !named.Groups[1].Value.Contains("...", StringComparison.Ordinal) && use.Matches(l).Count == 1;
                    var names = known ? named.Groups[1].Value.Split(',').Select(x => x.Split('=')[0].Split(':')).Where(p => p[0].Trim().Length > 0).ToDictionary(p => p[0].Trim(), p => p[^1].Trim(), StringComparer.Ordinal) : [];
                    foreach (var cb in inner)
                    {
                        if (!known) { Add(edges, user, cb); continue; }
                        if (!names.TryGetValue(cb.Name, out var local)) continue;
                        // 受け取った部品と、その中の入れ子の部品のうち、名前を使うもの
                        foreach (var v in ts.Where(v => v == user || (v.File == user.File && user.Start <= v.Start && v.End <= user.End)))
                            if (Body(v, lines, units).Any(b => b.Line != no && Mentions(b.Text, local))) Add(edges, v, cb);
                    }
                }
        }
    }

    /// <summary>ts の辺（呼び出し・JSX・要求）と、Bridge の受け口から C# の Type.Method への辺。</summary>
    static void AddTsEdges(IReadOnlyList<VUnit> units, IReadOnlyDictionary<string, string[]> lines, Dictionary<VUnit, HashSet<VUnit>> edges, Dictionary<(VUnit, VUnit), string> why)
    {
        var bridge = units.Where(u => u.Kind == "cs-reg").GroupBy(u => u.Name["Bridge:".Length..], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var ts = units.Where(u => u.Kind is "ts" or "ts-in").ToList();
        var imports = TsImports(units.Where(u => u.Kind == "ts-top").Select(u => u.File), lines);
        var csByName = units.Where(u => u.Kind == "cs").GroupBy(u => u.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var modules = units.Where(u => u.Kind == "ts-top").ToDictionary(u => u.File, StringComparer.Ordinal);
        foreach (var u in units.Where(u => u.Kind is "ts" or "ts-in" or "ts-top"))
        {
            // 関数はファイルの最上位の定数（選択肢の一覧など）を使う → そのファイルの module
            if (u.Kind != "ts-top" && modules.TryGetValue(u.File, out var mod)) Add(edges, u, mod);
            var prev = "";
            foreach (var (_, l) in Body(u, lines, units))
            {
                // 前の行が「… && (」「… ? (」で終わるときも条件つき（0.91A）
                var opened = prev.TrimEnd().EndsWith("&& (", StringComparison.Ordinal) || prev.TrimEnd().EndsWith("? (", StringComparison.Ordinal);
                prev = l;
                // その場に書いた処理（onClick={() => save()}）は操作で動く。要素の id が同じ行にあれば要素の結び付きで入るので、辺にしない（0.91A。id が無い行は、多めに数えて残す）
                var inline = TsHasId().IsMatch(l) ? InlineHandlers(l) : [];
                // 条件つきで出す部品（{screen === 'x' && <X/>}・a ? <X/> : <Y/>）は辺にしない: 出したかどうかはシナリオの到達した状態の要素で入る（ScenarioViews）
                var conditional = JsxTag().Matches(l).Where(m => opened || l[..m.Index].Contains("&&", StringComparison.Ordinal) || l[..m.Index].Contains(" ? ", StringComparison.Ordinal)).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                // 同じファイルの部品を先に（入れ子の処理・ファイルの中の関数）、無ければ import した名前のファイルの最上位の部品
                foreach (var n in Call().Matches(l).Where(m => !inline.Any(s => s.Start < m.Index && m.Index < s.End)).Select(m => m.Groups[1].Value).Concat(JsxTag().Matches(l).Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal))
                {
                    if (TsHandlerAttr().Matches(l).Any(h => h.Groups[1].Value == n)) continue;   // onClick={apply} は操作で動く（要素の結び付きで入る）
                    var same = ts.Where(v => v.File == u.File && v.Name == n && v != u && InScope(u, v, ts)).ToList();
                    var from = imports.GetValueOrDefault(u.File)?.GetValueOrDefault(n);
                    var targets = same.Count > 0 ? same : from is null ? [] : ts.Where(v => v.File == from && v.Kind == "ts" && v.Name == n).ToList();
                    if (conditional.Contains(n) && !Call().Matches(l).Any(c => c.Groups[1].Value == n)) continue;
                    foreach (var v in targets) Add(edges, u, v);
                }
                foreach (Match m in TsRequestName().Matches(l))
                    foreach (var v in bridge.GetValueOrDefault(m.Groups[1].Value) ?? [])
                    { Add(edges, u, v); why[(u, v)] = $"画面の要求 {m.Groups[1].Value}"; }
            }
        }
        AddHookEdges(units, ts, lines, imports, edges);
        foreach (var u in units.Where(u => u.Kind == "cs-reg"))
            foreach (var (_, l) in Body(u, lines, units))
                foreach (Match m in QualifiedCall().Matches(l))
                    foreach (var v in csByName.GetValueOrDefault(m.Groups[1].Value + "." + m.Groups[2].Value) ?? [])
                    { Add(edges, u, v); why.TryAdd((u, v), $"受け口から {v.Name}"); }
    }

    /// <summary>
    /// JSX の部品 → それを出す部品（内側の部品が出ているなら外側も動いている）。影響の辺には入れない（外側の変更が内側の確認点に効くとは言えない）:
    /// シナリオが動かした部品を数えるときだけ使う（<see cref="ScenarioViews"/>）。
    /// </summary>
    public static Dictionary<VUnit, HashSet<VUnit>> TsRenderParents(IReadOnlyList<VUnit> units, IReadOnlyDictionary<string, string[]> lines)
    {
        var parents = new Dictionary<VUnit, HashSet<VUnit>>();
        var ts = units.Where(u => u.Kind is "ts" or "ts-in").ToList();
        if (ts.Count == 0) return parents;
        var imports = TsImports(units.Where(u => u.Kind == "ts-top").Select(u => u.File), lines);
        foreach (var u in ts)
            foreach (var (_, l) in Body(u, lines, units))
                foreach (var n in JsxTag().Matches(l).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                {
                    var same = ts.Where(v => v.File == u.File && v.Name == n && v != u).ToList();
                    var from = imports.GetValueOrDefault(u.File)?.GetValueOrDefault(n);
                    foreach (var v in same.Count > 0 ? same : from is null ? [] : ts.Where(v => v.File == from && v.Kind == "ts" && v.Name == n))
                        Add(parents, v, u);
                }
        return parents;
    }

    /// <summary>tsx の要素の結び付き: 動的な id（'chk-' + x、`chk-${x}`）の前の部分が合う（推定）、onClick={name} の処理（確実）。</summary>
    static void LinkTsElement(Dictionary<(string, string), Dictionary<VUnit, string>> links, (string, string) key, string elementId, IReadOnlyList<VUnit> units,
        IReadOnlyDictionary<string, string[]> lines, string file, string line, int lineNo, bool hit)
    {
        if (!hit)
        {
            foreach (Match m in TsIdPrefix().Matches(line))
            {
                var prefix = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (prefix.Length >= 2 && elementId.StartsWith(prefix, StringComparison.Ordinal) && UnitAt(units, lines, file, lineNo) is { } u) { SetLink(links, key, u, $"動的な id {prefix}…（推定）", overwrite: false); hit = true; }
            }
            if (!hit) return;
        }
        // その場に書いた処理（onClick={() => save()}）が呼ぶ、この部品から見える処理（0.91A）
        if (InlineHandlers(line) is { Count: > 0 } spans && UnitAt(units, lines, file, lineNo) is { } owner)
        {
            var local = units.Where(v => v.File == file && v.Kind is "ts" or "ts-in").ToList();
            foreach (var n in Call().Matches(line).Where(m => spans.Any(s => s.Start < m.Index && m.Index < s.End)).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal))
                foreach (var v in local.Where(v => v.File == file && v.Name == n && InScope(owner, v, local)))
                    SetLink(links, key, v, "イベントの処理（確実）", overwrite: false);
        }
        foreach (Match h in TsHandlerAttr().Matches(line))
            foreach (var v in units.Where(v => v.File == file && v.Name == h.Groups[1].Value && v.Kind is "ts" or "ts-in"))
                SetLink(links, key, v, "イベントの処理（確実）", overwrite: false);
    }
}
