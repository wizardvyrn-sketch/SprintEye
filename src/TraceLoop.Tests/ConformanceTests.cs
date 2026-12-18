using System.Text.Json;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

/// <summary>
/// Core の読み取りと JSON Schema の適合（spec 03 §3.6.2）。サンプル台帳に機械的な変異を加え、スキーマでの合否（期待値）と
/// Core の合否が一致することを確かめる。期待値は prototype/ledger-schema-check/conformance_corpus.py が作る。
/// </summary>
public class ConformanceTests
{
    sealed record Case(string File, string Def, string Path, string Op, bool Valid);

    static List<Case> Corpus()
    {
        var path = Path.Combine(TestSupport.RepoRoot(), "prototype", "ledger-schema-check", "conformance-corpus.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return [.. doc.RootElement.GetProperty("cases").EnumerateArray().Select(c => new Case(
            c.GetProperty("file").GetString()!, c.GetProperty("def").GetString()!, c.GetProperty("path").GetString()!,
            c.GetProperty("op").GetString()!, c.GetProperty("valid").GetBoolean()))];
    }

    static YNode Clone(YNode n) => n switch
    {
        YMap m => m.Entries.Aggregate(new YMap { Line = m.Line }, (acc, e) => { acc.Add(e.Key, Clone(e.Value), e.Line); return acc; }),
        YSeq s => s.Items.Aggregate(new YSeq { Line = s.Line }, (acc, i) => { acc.Items.Add(Clone(i)); return acc; }),
        _ => n,
    };

    static YNode Step(YNode n, string seg) => n switch
    {
        YSeq s => s.Items[int.Parse(seg)],
        YMap m => m.Get(seg) ?? throw new InvalidOperationException($"道筋が違う: {seg}"),
        _ => throw new InvalidOperationException("道筋が違う"),
    };

    static YNode Apply(YNode root, string path, string op)
    {
        var d = Clone(root);
        var segs = path.Length == 0 ? [] : path.Split('/');
        if (op == "add") { ((YMap)segs.Aggregate(d, Step)).Add("zzz", YScalar.Str("x")); return d; }
        var parent = segs[..^1].Aggregate(d, Step);
        var key = segs[^1];
        YNode replacement = op switch
        {
            "int" => YScalar.Num(31), "empty" => YScalar.Str(""), "bad" => YScalar.Str("zzz-bad"), "neg" => YScalar.Num(-1),
            _ => null!,
        };
        if (parent is YMap m)
        {
            var i = m.Entries.FindIndex(e => e.Key == key);
            if (op == "del") m.Entries.RemoveAt(i); else m.Entries[i] = m.Entries[i] with { Value = replacement };
        }
        else
        {
            var s = (YSeq)parent; var i = int.Parse(key);
            if (op == "del") s.Items.RemoveAt(i); else s.Items[i] = replacement;
        }
        return d;
    }

    static bool CoreAccepts(string def, YNode node)
    {
        var d = new List<Diag>();
        object? r = def switch
        {
            "ledgerConfig" => LedgerCodec.ReadLedgerConfig(node, "x", d),
            "seq" => LedgerCodec.ReadSeq(node, "x", d),
            "localConfig" => LedgerCodec.ReadLocalConfig(node, "x", d),
            "feature" => LedgerCodec.ReadFeature(node, "x", d),
            "testItem" => LedgerCodec.ReadTestItem(node, "x", d),
            "changeRequest" => LedgerCodec.ReadChangeRequest(node, "x", d),
            "discussion" => LedgerCodec.ReadDiscussion(node, "x", d),
            _ => throw new InvalidOperationException(def),
        };
        return r is not null && d.All(x => x.Severity != Severity.Error);
    }

    [Fact]
    public void Core_agrees_with_the_json_schema_on_every_mutation()
    {
        var corpus = Corpus();
        Assert.True(corpus.Count > 1000, "コーパスが小さすぎる（作り直しが要るかもしれない）");
        var originals = corpus.Select(c => c.File).Distinct().ToDictionary(f => f, f => YamlCodec.Parse(File.ReadAllText(Path.Combine(TestSupport.SampleLedger, f))));
        var mismatches = new List<string>();
        foreach (var c in corpus)
        {
            var core = CoreAccepts(c.Def, Apply(originals[c.File], c.Path, c.Op));
            if (core != c.Valid) mismatches.Add($"{c.File} {c.Op} {c.Path}: スキーマ={(c.Valid ? "有効" : "無効")} Core={(core ? "有効" : "無効")}");
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count}/{corpus.Count} 件で判定が違う:\n" + string.Join("\n", mismatches.Take(40)));
    }
}
