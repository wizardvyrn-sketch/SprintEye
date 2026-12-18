using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace TraceLoop.Core.Yaml;

/// <summary>YAML を読めない（構文の誤り・規則違反）。<see cref="Line"/> は 1 始まり（不明なら 0）。</summary>
public sealed class YamlSyntaxException(string message, int line) : Exception(message)
{
    public int Line { get; } = line;
}

/// <summary>
/// 台帳の YAML の読み書き（spec 03 §3.6.2）。
/// 読み: YAML 1.2 コア相当。引用符つき・ブロックは常に文字列。引用符なしで型を持つのは true/false/null/整数/小数だけ
///       （no・on・日付・0755 などは文字列）。重複キー・アンカー・別名・複数文書はエラー。
/// 書き: ブロック形式、文字列は常にダブルクォート（複数行は |）、空の配列は []、改行 LF、BOM なし。キーの順は呼び出し側が決める。
/// </summary>
public static class YamlCodec
{
    static readonly Regex IntRx = new(@"^-?(0|[1-9][0-9]*)$", RegexOptions.Compiled);
    static readonly Regex FloatRx = new(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][-+]?[0-9]+)?$", RegexOptions.Compiled);

    public static YNode Parse(string text)
    {
        var ys = new YamlStream();
        try
        {
            ys.Load(new StringReader(text));
        }
        catch (YamlException e)
        {
            var msg = e.Message.StartsWith("Duplicate key", StringComparison.Ordinal)
                ? $"キー '{e.Message["Duplicate key".Length..].Trim()}' が重複しています"
                : $"YAML の書き方が正しくありません: {Brief(e.Message)}";
            throw new YamlSyntaxException(msg, (int)e.Start.Line);
        }
        catch (InvalidOperationException)
        {
            // 括弧・引用符の閉じ忘れなど。YamlDotNet は位置を返さないことがある
            throw new YamlSyntaxException("YAML の書き方が正しくありません（括弧・引用符の閉じ忘れなど。位置は特定できません）", 0);
        }
        if (ys.Documents.Count == 0) throw new YamlSyntaxException("空のファイルです", 0);
        if (ys.Documents.Count != 1) throw new YamlSyntaxException("1 つのファイルに複数の YAML 文書（---）は書けません", 0);
        return Convert(ys.Documents[0].RootNode);
    }

    static string Brief(string m) => m.Split('\n')[0].Trim();

    static YNode Convert(YamlNode n)
    {
        int line = (int)n.Start.Line;
        if (!n.Anchor.IsEmpty) throw new YamlSyntaxException("アンカー・別名（&・*）は使えません", line);
        switch (n)
        {
            case YamlMappingNode m:
                var map = new YMap { Line = line };
                foreach (var (k, v) in m.Children)
                {
                    if (k is not YamlScalarNode ks) throw new YamlSyntaxException("キーは文字列で書いてください", (int)k.Start.Line);
                    var key = ks.Value ?? "";
                    if (map.Has(key)) throw new YamlSyntaxException($"キー '{key}' が重複しています", (int)ks.Start.Line);
                    map.Add(key, Convert(v), (int)ks.Start.Line);
                }
                return map;
            case YamlSequenceNode s:
                var seq = new YSeq { Line = line };
                foreach (var c in s.Children) seq.Items.Add(Convert(c));
                return seq;
            case YamlScalarNode sc:
                if (!sc.Tag.IsEmpty && !sc.Tag.Value.StartsWith("tag:yaml.org,2002:", StringComparison.Ordinal))
                    throw new YamlSyntaxException($"タグ '{sc.Tag}' は使えません", line);
                return Scalar(sc, line);
            default:
                throw new YamlSyntaxException("アンカー・別名（&・*）は使えません", line);
        }
    }

    static YScalar Scalar(YamlScalarNode sc, int line)
    {
        var v = sc.Value;
        if (sc.Style != ScalarStyle.Plain) return YScalar.Str(v ?? "", line);
        if (string.IsNullOrEmpty(v) || v is "~" or "null") return YScalar.Null(line);
        if (v is "true" or "false") return YScalar.Flag(v == "true", line);
        if (IntRx.IsMatch(v) && long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return YScalar.Num(l, line);
        if (FloatRx.IsMatch(v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
            return new YScalar { Kind = YKind.Float, Float = d, Line = line };
        return YScalar.Str(v, line);
    }

    public static string Write(YNode root)
    {
        var sw = new StringWriter { NewLine = "\n" };
        var em = new Emitter(sw, new EmitterSettings(bestIndent: 2, bestWidth: int.MaxValue, isCanonical: false, maxSimpleKeyLength: 1024, skipAnchorName: true, indentSequences: true).WithNewLine("\n"));
        em.Emit(new StreamStart());
        em.Emit(new DocumentStart(null, null, true));
        Emit(em, root);
        em.Emit(new DocumentEnd(true));
        em.Emit(new StreamEnd());
        return sw.ToString();
    }

    static YamlDotNet.Core.Events.Scalar Plain(string s) => new(AnchorName.Empty, TagName.Empty, s, ScalarStyle.Plain, true, false);

    static void Emit(Emitter em, YNode n)
    {
        switch (n)
        {
            case YMap m:
                em.Emit(new MappingStart(AnchorName.Empty, TagName.Empty, true, m.Entries.Count == 0 ? MappingStyle.Flow : MappingStyle.Block));
                foreach (var e in m.Entries)
                {
                    // 数値・真偽値・null に見えるキー（"2611" など）は引用符つきで書く（読み手によって整数のキーになるのを避ける）
                    var plainKey = !(e.Key.Length == 0 || IntRx.IsMatch(e.Key) || FloatRx.IsMatch(e.Key) || e.Key is "true" or "false" or "null" or "~");
                    em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, e.Key, plainKey ? ScalarStyle.Plain : ScalarStyle.DoubleQuoted, plainKey, !plainKey));
                    Emit(em, e.Value);
                }
                em.Emit(new MappingEnd());
                break;
            case YSeq s:
                em.Emit(new SequenceStart(AnchorName.Empty, TagName.Empty, true, s.Items.Count == 0 ? SequenceStyle.Flow : SequenceStyle.Block));
                foreach (var i in s.Items) Emit(em, i);
                em.Emit(new SequenceEnd());
                break;
            case YScalar { Kind: YKind.Str } str:
                var text = str.Text ?? "";
                em.Emit(new YamlDotNet.Core.Events.Scalar(AnchorName.Empty, TagName.Empty, text, text.Contains('\n') ? ScalarStyle.Literal : ScalarStyle.DoubleQuoted, false, true));
                break;
            case YScalar { Kind: YKind.Bool } b:
                em.Emit(Plain(b.Bool ? "true" : "false"));
                break;
            case YScalar { Kind: YKind.Int } i:
                em.Emit(Plain(i.Int.ToString(CultureInfo.InvariantCulture)));
                break;
            case YScalar { Kind: YKind.Float } f:
                em.Emit(Plain(f.Float.ToString("R", CultureInfo.InvariantCulture)));
                break;
            default:
                em.Emit(Plain("null"));
                break;
        }
    }

    /// <summary>ファイルのバイト列を文字列にする。UTF-8（BOM は許す）。不正なバイトはエラー。</summary>
    public static string ToText(byte[] bytes)
    {
        var enc = new UTF8Encoding(false, true);
        try
        {
            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            return enc.GetString(hasBom ? bytes[3..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new YamlSyntaxException("UTF-8 として読めません（UTF-8・BOM なしで保存してください）", 0);
        }
    }
}
