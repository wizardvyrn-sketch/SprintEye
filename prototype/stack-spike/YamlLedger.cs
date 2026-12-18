using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Json.Schema;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace StackSpike;

/// <summary>
/// spec 03 §3.6.2 の条件を YamlDotNet + JsonSchema.Net で満たせるかの確認。
/// 読み: YAML 1.2 コア相当（引用符つきは常に文字列。引用符なしは true/false/null/整数/小数だけ型を持ち、
///       no・yes・on・日付などは文字列）。 書き: 文字列は常にダブルクォート、複数行は | 、キー順は入力の順。
/// </summary>
public static class YamlLedger
{
    static readonly Regex IntRx = new(@"^-?(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    static readonly Regex FloatRx = new(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?$", RegexOptions.Compiled);

    public static JsonNode? ReadYaml(string text)
    {
        var ys = new YamlStream();
        ys.Load(new StringReader(text));
        if (ys.Documents.Count != 1) throw new InvalidDataException($"documents={ys.Documents.Count}");
        return ToJson(ys.Documents[0].RootNode);
    }

    static JsonNode? ToJson(YamlNode n)
    {
        switch (n)
        {
            case YamlMappingNode m:
                var o = new JsonObject();
                foreach (var (k, v) in m.Children)
                {
                    var key = ((YamlScalarNode)k).Value ?? "";
                    if (o.ContainsKey(key)) throw new InvalidDataException($"duplicate key: {key}");
                    o[key] = ToJson(v);
                }
                return o;
            case YamlSequenceNode s:
                var a = new JsonArray();
                foreach (var c in s.Children) a.Add(ToJson(c));
                return a;
            case YamlScalarNode sc:
                return Scalar(sc);
            default:
                throw new NotSupportedException(n.GetType().Name);
        }
    }

    static JsonNode? Scalar(YamlScalarNode sc)
    {
        var v = sc.Value;
        if (sc.Style != ScalarStyle.Plain) return v;             // 引用符つき・ブロックは文字列
        if (string.IsNullOrEmpty(v) || v is "~" or "null") return null;
        if (v is "true" or "false") return JsonValue.Create(v == "true");
        if (IntRx.IsMatch(v) && long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
        if (FloatRx.IsMatch(v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
        return v;                                                // no / yes / on / 日付 / 0755 などは文字列のまま
    }

    public static string WriteYaml(JsonNode? root)
    {
        var sw = new StringWriter { NewLine = "\n" };
        var em = new Emitter(sw, new EmitterSettings(bestIndent: 2, bestWidth: int.MaxValue, isCanonical: false, maxSimpleKeyLength: 1024, skipAnchorName: true, indentSequences: true));
        em.Emit(new StreamStart());
        em.Emit(new DocumentStart(null, null, true));
        Emit(em, root);
        em.Emit(new DocumentEnd(true));
        em.Emit(new StreamEnd());
        return sw.ToString();
    }

    static void Emit(Emitter em, JsonNode? n)
    {
        switch (n)
        {
            case null:
                em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, "null", ScalarStyle.Plain, true, false));
                break;
            case JsonObject o:
                em.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, true, MappingStyle.Block));
                foreach (var (k, v) in o)
                {
                    em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, k, ScalarStyle.Plain, true, false));
                    Emit(em, v);
                }
                em.Emit(new MappingEnd());
                break;
            case JsonArray a:
                em.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, a.Count == 0 ? SequenceStyle.Flow : SequenceStyle.Block));
                foreach (var v in a) Emit(em, v);
                em.Emit(new SequenceEnd());
                break;
            case JsonValue val:
                if (val.TryGetValue<string>(out var s))
                {
                    var style = s.Contains('\n') ? ScalarStyle.Literal : ScalarStyle.DoubleQuoted;
                    em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, s, style, false, true));
                }
                else if (val.TryGetValue<bool>(out var b))
                    em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, b ? "true" : "false", ScalarStyle.Plain, true, false));
                else
                    em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, val.ToJsonString(), ScalarStyle.Plain, true, false));
                break;
        }
    }

    /// <summary>ledger.schema.json の $defs[defName] で node を検査し、エラー文のリストを返す。</summary>
    public static List<string> Validate(JsonObject schemaRoot, string defName, JsonNode? node)
    {
        var s = (JsonObject)schemaRoot.DeepClone();
        s["$ref"] = $"#/$defs/{defName}";
        s.Remove("$id");
        var schema = JsonSchema.FromText(s.ToJsonString());
        var element = System.Text.Json.JsonSerializer.SerializeToElement(node);
        var res = schema.Evaluate(element, new EvaluationOptions { OutputFormat = OutputFormat.Hierarchical });
        var errors = new List<string>();
        if (res.IsValid) return errors;
        // 階層出力で「不合格の枝」だけをたどり、葉のエラーを集める。
        // 一覧出力（OutputFormat.Hierarchical）だと if の評価や、通った anyOf の落ちた枝まで混ざって誤解を招く。
        var seen = new HashSet<string>();
        Collect(res);
        void Collect(EvaluationResults r)
        {
            if (r.IsValid) return;
            var path = r.EvaluationPath.ToString();
            if (path.EndsWith("/if") || path.Contains("/if/")) return;     // if の条件が偽なのは違反ではない
            if (r.Errors is { Count: > 0 })
                foreach (var (keyword, message) in r.Errors)
                {
                    if (keyword is "properties" or "items" or "allOf" or "anyOf" or "oneOf" or "if" or "then" or "else" or "additionalProperties" or "$ref") continue;
                    var loc = r.InstanceLocation.ToString();
                    var line = $"{(loc.Length > 0 ? loc : "(root)")}: [{keyword}] {message}";
                    if (seen.Add(line)) errors.Add(line);
                }
            foreach (var d in r.Details ?? []) Collect(d);
        }
        return errors;
    }
}
