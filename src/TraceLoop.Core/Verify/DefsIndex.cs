using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;

namespace TraceLoop.Core.Verify;

/// <summary>定義のフォルダを索引にした結果。Notes は索引に入れなかったもの（黙って落とさない）。</summary>
public sealed record DefsIndexResult(JsonObject Index, int Terminals, int Elements, int States, int Scenarios, IReadOnlyList<string> Notes);

/// <summary>StateScope の定義を読めない（フォルダ・ファイルが無い、YAML の誤り、形が違う）。</summary>
public sealed class DefsIndexException(string message) : Exception(message);

/// <summary>
/// 0.79A（拡張サイクルの段 B の入口、[仮案-65]）: StateScope の定義のフォルダ（<c>system.yaml</c>・<c>screens/</c>・<c>model/</c>・<c>scenarios/</c>）を、
/// StateScope 本体なしで <c>statescope-index/1</c> の形にする（<c>trace verify index</c>）。StateScope の <c>export --index</c> の代わりではなく、
/// 照合（<see cref="VerifyEngine"/>）が読む項目だけ: 端末（名前・アダプタ・起動するファイル名・画面・要素・状態・禁止）、シナリオ（起動・手順の操作と到達）。
/// 制約・一致・出来事・ダイアログの扱い・探索は入れない（あれば Notes に出す）。読むだけ。値（入力の文字・期待の値）は索引に入れない。
/// </summary>
public static class DefsIndex
{
    public const string Tool = "traceloop-defs-index";

    /// <summary>StateScope の手順のキー（1.61A まで）。これ以外は Notes に出す。</summary>
    static readonly HashSet<string> KnownStepKeys = new(StringComparer.Ordinal)
    {
        "on", "do", "reach", "capture", "wait", "hold", "continueOnFailure", "note", "parallel", "sync", "onlyIn", "quiet", "dialogs", "check", "fault", "probe",
    };

    /// <summary>
    /// 0.83A: コマンド行の語のうち、定義フォルダの中にあるファイル（定義フォルダからの相対、/ 区切り）。StateScope 1.61A の索引の <c>commands[].files</c> と同じ規則。
    /// </summary>
    internal static List<string> CommandFiles(string defsDir, string? run)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(run)) return [];
        var root = Path.GetFullPath(defsDir);
        foreach (var raw in run.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var word = raw.Trim('"', '\'');
            if (word.Length == 0 || Path.IsPathRooted(word) || word.StartsWith('-')) continue;
            string full;
            try { full = Path.GetFullPath(Path.Combine(root, word.Replace('\\', Path.DirectorySeparatorChar))); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            if (File.Exists(full) && full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                files.Add(Path.GetRelativePath(root, full).Replace('\\', '/'));
        }
        return [.. files];
    }

    public static DefsIndexResult Build(string defsDir)
    {
        if (!Directory.Exists(defsDir)) throw new DefsIndexException($"定義のフォルダがありません: {defsDir}");
        var sysPath = Path.Combine(defsDir, "system.yaml");
        if (!File.Exists(sysPath)) throw new DefsIndexException($"system.yaml がありません: {sysPath}");
        var notes = new List<string>();
        var sys = Load(sysPath) as YamlMappingNode ?? throw new DefsIndexException("system.yaml の形が違います（マッピングではありません）");
        foreach (var k in new[] { "constraints", "agreements" })
            if (Get(sys, k) is YamlSequenceNode { Children.Count: > 0 } s) notes.Add($"system.yaml の {k}（{s.Children.Count} 件）は索引に入れていません");

        // 端末: system.yaml の terminals
        var terms = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var elemKeys = new Dictionary<string, SortedDictionary<string, JsonObject>>(StringComparer.Ordinal);
        var screens = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        var states = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        var forbidden = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        if (Get(sys, "terminals") is not YamlMappingNode tmap || tmap.Children.Count == 0) throw new DefsIndexException("system.yaml に terminals がありません");
        foreach (var (k, v) in tmap.Children)
        {
            var name = Str(k)!;
            var t = v as YamlMappingNode ?? throw new DefsIndexException($"端末 {name} の形が違います");
            var launch = new JsonObject();
            if (Get(t, "launch") is YamlMappingNode l && Str(Get(l, "path")) is { } path)
                launch["file"] = path.Replace('\\', '/').Split('/')[^1];
            var o = new JsonObject { ["name"] = name, ["adapter"] = Str(Get(t, "adapter")) ?? "", ["launch"] = launch };
            if (Str(Get(t, "like")) is { } like) o["like"] = like;
            terms[name] = o;
            elemKeys[name] = new(StringComparer.Ordinal);
            screens[name] = []; states[name] = []; forbidden[name] = [];
        }
        JsonObject Term(string n, string file) => terms.TryGetValue(n, out var t) ? t : throw new DefsIndexException($"{file}: 端末 {n} は system.yaml にありません");

        // 画面と要素: screens/*.yaml（terminal: 名前）
        foreach (var f in Files(defsDir, "screens"))
        {
            var m = Load(f) as YamlMappingNode ?? throw new DefsIndexException($"{Rel(defsDir, f)} の形が違います");
            var tn = Str(Get(m, "terminal")) ?? throw new DefsIndexException($"{Rel(defsDir, f)} に terminal がありません");
            Term(tn, Rel(defsDir, f));
            foreach (var s in Seq(Get(m, "screens")).OfType<YamlMappingNode>())
                screens[tn].Add(new JsonObject { ["id"] = Str(Get(s, "id")), ["exists"] = new JsonArray(Seq(Get(s, "exists")).Select(x => (JsonNode?)Str(x)).ToArray()) });
            if (Get(m, "elements") is YamlMappingNode em)
                foreach (var (ek, ev) in em.Children)
                {
                    var key = Str(ek)!;
                    var e = new JsonObject { ["key"] = key };
                    if (ev is YamlMappingNode emap)
                    {
                        if (Str(Get(emap, "id")) is { } id) e["id"] = id;
                        if (Str(Get(emap, "name")) is { } nm) e["name"] = nm;
                        if (Str(Get(emap, "css")) is { } css) e["css"] = css;
                    }
                    elemKeys[tn][key] = e;
                }
        }

        // 状態と禁止: model/*.yaml（terminals: 名前: states / forbidden）
        foreach (var f in Files(defsDir, "model"))
        {
            var m = Load(f) as YamlMappingNode ?? throw new DefsIndexException($"{Rel(defsDir, f)} の形が違います");
            if (Get(m, "terminals") is not YamlMappingNode mt) continue;
            foreach (var (k, v) in mt.Children)
            {
                var tn = Str(k)!;
                Term(tn, Rel(defsDir, f));
                if (v is not YamlMappingNode tv) continue;
                if (Get(tv, "states") is YamlMappingNode sm)
                    foreach (var (sk, sv) in sm.Children)
                    {
                        var expectKeys = sv is YamlMappingNode svm && Get(svm, "expect") is YamlMappingNode ex ? ex.Children.Keys.Select(x => Str(x)!).ToList() : [];
                        states[tn].Add(new JsonObject
                        {
                            ["name"] = Str(sk), ["screen"] = sv is YamlMappingNode s2 ? Str(Get(s2, "screen")) : null,
                            ["expectKeys"] = new JsonArray(expectKeys.Select(x => (JsonNode?)x).ToArray()),
                            ["elements"] = new JsonArray(expectKeys.Select(ElementOf).Distinct(StringComparer.Ordinal).Select(x => (JsonNode?)x).ToArray()),
                            ["actions"] = new JsonArray(),
                        });
                    }
                foreach (var fb in Seq(Get(tv, "forbidden")).OfType<YamlMappingNode>())
                {
                    var o = new JsonObject();
                    if (Str(Get(fb, "name")) is { } n) o["name"] = n;
                    if (Get(fb, "process") is { } p) o["process"] = Str(p);
                    if (Str(Get(fb, "dialog")) is { } d) o["dialog"] = d;
                    if (o.Count == 0) o["name"] = $"forbidden-{forbidden[tn].Count + 1}";
                    forbidden[tn].Add(o);
                }
                foreach (var k2 in new[] { "events", "dialogs" })
                    if (Get(tv, k2) is YamlNode n2 && Seq(n2).Count + (n2 is YamlMappingNode mm ? mm.Children.Count : 0) > 0) notes.Add($"{Rel(defsDir, f)} の {tn}.{k2} は索引に入れていません");
            }
        }

        // 0.83A: system.yaml の commands（確認が使う名前 → コマンド行。索引には名前と、コマンド行に書いた定義フォルダの中のファイルだけ）
        var commands = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (Get(sys, "commands") is YamlMappingNode cmap)
            foreach (var (ck, cv) in cmap.Children)
                commands[Str(ck)!] = cv is YamlMappingNode cvm ? Str(Get(cvm, "run")) : null;
        var usedCommands = new SortedSet<string>(StringComparer.Ordinal);

        // シナリオ: scenarios/*.yaml（ID はファイル名）
        var scenarios = new JsonArray();
        foreach (var f in Files(defsDir, "scenarios"))
        {
            var m = Load(f) as YamlMappingNode ?? throw new DefsIndexException($"{Rel(defsDir, f)} の形が違います");
            var id = Path.GetFileNameWithoutExtension(f);
            var launch = Get(m, "setup") is YamlMappingNode setup ? Seq(Get(setup, "launch")).Select(x => Str(x)!).ToList() : [];
            foreach (var tn in launch) Term(tn, Rel(defsDir, f));
            var steps = new JsonArray();
            int no = 0;
            foreach (var st in Seq(Get(m, "steps")).OfType<YamlMappingNode>())
            {
                no++;
                var on = Str(Get(st, "on"));
                var step = new JsonObject { ["path"] = no.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                if (on is not null) { Term(on, Rel(defsDir, f)); step["on"] = on; }
                var ops = new JsonArray();
                if (Get(st, "do") is YamlMappingNode dm)
                    foreach (var (dk, dv) in dm.Children)
                    {
                        var kind = Str(dk)!;
                        IEnumerable<string> els = dv switch
                        {
                            YamlScalarNode s => [s.Value ?? ""],
                            YamlMappingNode mm => mm.Children.Keys.Select(x => Str(x)!),
                            _ => [],
                        };
                        foreach (var e in els.Where(e => e.Length > 0)) ops.Add(new JsonObject { ["kind"] = kind, ["element"] = e });
                    }
                if (ops.Count > 0 && on is null) notes.Add($"{Rel(defsDir, f)} の手順 {no} は端末（on）が無いので、操作を索引に入れていません");
                else if (ops.Count > 0) step["ops"] = ops;
                if (Get(st, "reach") is YamlMappingNode rm && on is not null)
                {
                    var r = new JsonObject { ["terminal"] = on, ["state"] = Str(Get(rm, "state")) };
                    if (Get(rm, "expect") is YamlMappingNode ex) r["expectKeys"] = new JsonArray(ex.Children.Keys.Select(x => (JsonNode?)Str(x)).ToArray());
                    step["reach"] = r;
                }
                foreach (var k in new[] { "fault", "probe", "sync", "onlyIn", "parallel" })
                    if (Get(st, k) is not null) notes.Add($"{Rel(defsDir, f)} の手順 {no} の {k} は索引に入れていません");
                // 0.83A [仮案-69]: StateScope 1.61A の確認（check）。コマンドの名前と合否の約束だけ（コマンド行・環境変数の値は入れない）
                if (Get(st, "check") is YamlMappingNode cm)
                {
                    var cmd = Str(Get(cm, "command")) ?? throw new DefsIndexException($"{Rel(defsDir, f)} の手順 {no} の check に command がありません");
                    if (!commands.ContainsKey(cmd)) throw new DefsIndexException($"{Rel(defsDir, f)} の手順 {no} の check: コマンド {cmd} は system.yaml の commands にありません");
                    step["check"] = new JsonObject { ["command"] = cmd, ["pass"] = Str(Get(cm, "pass")) ?? "exit0" };
                    usedCommands.Add(cmd);
                }
                // 知らないキー（新しい版の StateScope の書き方など）は黙って捨てない
                foreach (var (sk, _) in st.Children)
                    if (Str(sk) is { } key && !KnownStepKeys.Contains(key)) notes.Add($"{Rel(defsDir, f)} の手順 {no} の {key} は知らないキーなので索引に入れていません");
                steps.Add(step);
            }
            var sc = new JsonObject { ["id"] = id, ["title"] = Str(Get(m, "title")) ?? id, ["launch"] = new JsonArray(launch.Select(x => (JsonNode?)x).ToArray()), ["steps"] = steps };
            if (Str(Get(m, "skip")) == "true") sc["skip"] = true;
            if (Get(m, "explore") is not null) notes.Add($"{Rel(defsDir, f)} の explore は索引に入れていません");
            scenarios.Add(sc);
        }
        if (scenarios.Count == 0) notes.Add("シナリオがありません（scenarios/*.yaml）");

        // 要素の参照の点検: 定義に無い要素を手順・状態が使っていれば Notes に（索引には入れたまま）
        int elementCount = 0, stateCount = 0;
        var termArr = new JsonArray();
        foreach (var (tn, t) in terms)
        {
            var used = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var s in states[tn]) foreach (var e in s!["elements"]!.AsArray()) used.Add(e!.GetValue<string>());
            foreach (var sc in scenarios) foreach (var st in sc!["steps"]!.AsArray())
                if (st!["on"]?.GetValue<string>() == tn) foreach (var op in st["ops"]?.AsArray() ?? []) used.Add(op!["element"]!.GetValue<string>());
            foreach (var u in used.Where(u => !elemKeys[tn].ContainsKey(u))) notes.Add($"端末 {tn} の要素 {u} が screens/ にありません");
            t["screens"] = screens[tn];
            t["elements"] = new JsonArray(elemKeys[tn].Values.Select(x => (JsonNode?)x).ToArray());
            t["states"] = states[tn];
            t["forbidden"] = forbidden[tn];
            t["events"] = new JsonArray();
            t["dialogs"] = new JsonArray();
            elementCount += elemKeys[tn].Count; stateCount += states[tn].Count;
            termArr.Add(t);
        }
        var index = new JsonObject
        {
            ["format"] = VerifyEngine.IndexFormat, ["tool"] = Tool, ["system"] = Str(Get(sys, "name")) ?? Path.GetFileName(Path.GetFullPath(defsDir)),
            ["terminals"] = termArr, ["constraints"] = new JsonArray(), ["agreements"] = new JsonArray(), ["scenarios"] = scenarios,
        };
        if (usedCommands.Count > 0)
            index["commands"] = new JsonArray(usedCommands.Select(n =>
            {
                var o = new JsonObject { ["name"] = n };
                if (CommandFiles(defsDir, commands[n]) is { Count: > 0 } cf) o["files"] = new JsonArray(cf.Select(x => (JsonNode?)x).ToArray());
                return (JsonNode?)o;
            }).ToArray());
        return new DefsIndexResult(index, terms.Count, elementCount, stateCount, scenarios.Count, notes);
    }

    /// <summary>期待のキー（<c>crSt3.text</c>）の要素（<c>crSt3</c>）。</summary>
    public static string ElementOf(string expectKey) => expectKey.Split('.')[0];

    static IEnumerable<string> Files(string dir, string sub)
    {
        var d = Path.Combine(dir, sub);
        if (!Directory.Exists(d)) return [];
        return Directory.EnumerateFiles(d, "*.yaml").Concat(Directory.EnumerateFiles(d, "*.yml")).OrderBy(x => Path.GetFileName(x), StringComparer.Ordinal);
    }

    static string Rel(string root, string f) => Path.GetRelativePath(root, f).Replace('\\', '/');

    static YamlNode? Load(string path)
    {
        var ys = new YamlStream();
        try { ys.Load(new StringReader(File.ReadAllText(path))); }
        catch (YamlDotNet.Core.YamlException e) { throw new DefsIndexException($"{Path.GetFileName(path)} の YAML を読めません（{e.Start.Line} 行目）: {e.Message.Split('\n')[0]}"); }
        return ys.Documents.Count == 0 ? null : ys.Documents[0].RootNode;
    }

    static YamlNode? Get(YamlMappingNode m, string key) => m.Children.TryGetValue(new YamlScalarNode(key), out var v) ? v : null;
    static string? Str(YamlNode? n) => n is YamlScalarNode s ? s.Value : null;
    static IReadOnlyList<YamlNode> Seq(YamlNode? n) => n is YamlSequenceNode s ? s.Children.ToList() : [];
}
