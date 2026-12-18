using System.Diagnostics;
using System.Text.Json.Nodes;
using StackSpike;

// 使い方:
//   dotnet run -c Release -- yaml  <台帳フォルダ> [--negative]
//   dotnet run -c Release -- excel <出力フォルダ>
//   dotnet run -c Release -- sqlite
//   dotnet run -c Release -- dump  <xlsx>      # ブックの中身（シート・結合・型）を ExcelDataReader で読んで表示
var cmd = args.Length > 0 ? args[0] : "";
return cmd switch
{
    "yaml" => Yaml(args[1]),
    "excel" => ExcelSpike.Run(args[1]),
    "sqlite" => SqliteSpike.Run(),
    "dump" => ExcelSpike.Dump(args[1]),
    _ => Usage(),
};

static int Usage() { Console.Error.WriteLine("yaml <dir> | excel <outdir> | sqlite"); return 2; }

static int Yaml(string dir)
{
    var schemaPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../docs/spec/schema/ledger.schema.json"));
    var schema = (JsonObject)JsonNode.Parse(File.ReadAllText(schemaPath))!;
    var targets = new List<(string path, string def)>();
    foreach (var (f, d) in new[] { ("ledger.yml", "ledgerConfig"), ("seq.yml", "seq"), ("local.example.yml", "localConfig") })
        if (File.Exists(Path.Combine(dir, f))) targets.Add((Path.Combine(dir, f), d));
    foreach (var (sub, d) in new[] { ("features", "feature"), ("tests", "testItem"), ("changes", "changeRequest"), ("discussions", "discussion") })
        if (Directory.Exists(Path.Combine(dir, sub)))
            foreach (var p in Directory.GetFiles(Path.Combine(dir, sub), "*.yml").OrderBy(x => x)) targets.Add((p, d));

    int bad = 0, rt = 0, quoted = 0;
    var sw = Stopwatch.StartNew();
    foreach (var (path, def) in targets)
    {
        var text = File.ReadAllText(path);
        var node = YamlLedger.ReadYaml(text);
        var errs = YamlLedger.Validate(schema, def, node);
        foreach (var e in errs) { Console.WriteLine($"ERROR {Path.GetFileName(path)}: {e}"); bad++; }

        // 往復: 読む → 書く → 読む で同じ内容か
        var written = YamlLedger.WriteYaml(node);
        var again = YamlLedger.ReadYaml(written);
        if (JsonNode.DeepEquals(node, again)) rt++; else { Console.WriteLine($"ROUNDTRIP-DIFF {Path.GetFileName(path)}"); bad++; }

        // 書き出しの規則: 文字列値はすべて " で始まる（キーと数値・真偽値・null を除く）
        foreach (var line in written.Split('\n'))
        {
            var t = line.TrimStart(' ', '-');
            var i = t.IndexOf(": ", StringComparison.Ordinal);
            if (i > 0 && !t.EndsWith(':') && t[(i + 2)..] is var v && v.Length > 0 && v[0] == '"') quoted++;
        }
        if (path.EndsWith("C2611_001.yml") || path.EndsWith("Q2611_001.yml"))
        {
            var outDir = Path.Combine(Path.GetTempPath(), "stack-spike-out"); Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, Path.GetFileName(path)), written);
        }
    }
    Console.WriteLine($"checked {targets.Count} files, roundtrip-ok {rt}, quoted-string-values {quoted}, {sw.ElapsedMilliseconds} ms, problems {bad}");

    // 落とし穴の確認（引用符なしの値の読まれ方）
    var probe = YamlLedger.ReadYaml("no: 31\nb: no\nc: on\nd: 2026-11-05\ne: 0755\nf: \"31\"\ng: ~\nh: true\ni: 1.5\nj: 1_000\nk: 0x1F\nl: yes\n")!.AsObject();
    Console.WriteLine("probe: " + string.Join(", ", probe.Select(kv => $"{kv.Key}={(kv.Value is null ? "null" : kv.Value.GetValueKind() + ":" + kv.Value.ToJsonString())}")));
    try { YamlLedger.ReadYaml("a: 1\na: 2\n"); Console.WriteLine("duplicate key: 許された"); }
    catch (Exception e) { Console.WriteLine($"duplicate key: 拒否される（{e.GetType().Name}）"); }
    return bad == 0 ? 0 : 1;
}
