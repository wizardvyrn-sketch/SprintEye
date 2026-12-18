using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

public class YamlCodecTests
{
    static YMap Map(string yaml) => (YMap)YamlCodec.Parse(yaml);

    [Fact]
    public void Quoted_values_are_always_strings()
    {
        var m = Map("a: \"31\"\nb: \"true\"\nc: \"2026-11-05\"\n");
        Assert.All(m.Entries, e => Assert.Equal(YKind.Str, ((YScalar)e.Value).Kind));
    }

    [Fact]
    public void Unquoted_scalars_only_true_false_null_numbers_get_types()
    {
        var m = Map("i: 31\nf: 1.5\nt: true\nn: null\ne:\nd: 2026-11-05\nno: no\non: on\noct: 0755\ns: hello\n");
        Assert.Equal(YKind.Int, ((YScalar)m.Get("i")!).Kind);
        Assert.Equal(YKind.Float, ((YScalar)m.Get("f")!).Kind);
        Assert.Equal(YKind.Bool, ((YScalar)m.Get("t")!).Kind);
        Assert.Equal(YKind.Null, ((YScalar)m.Get("n")!).Kind);
        Assert.Equal(YKind.Null, ((YScalar)m.Get("e")!).Kind);
        // 日付・no・on・先頭 0 の数字は文字列のまま（YAML 1.1 の落とし穴を踏まない）
        foreach (var k in new[] { "d", "no", "on", "oct", "s" }) Assert.Equal(YKind.Str, ((YScalar)m.Get(k)!).Kind);
        Assert.Equal("no", ((YScalar)m.Get("no")!).Text);
    }

    [Fact]
    public void Duplicate_keys_are_an_error_with_a_line_number()
    {
        var e = Assert.Throws<YamlSyntaxException>(() => YamlCodec.Parse("a: \"x\"\nb: \"y\"\na: \"z\"\n"));
        Assert.Equal(3, e.Line);
        Assert.Contains("重複", e.Message);
    }

    [Theory]
    [InlineData("a: &x \"v\"\nb: *x\n", "アンカー")]
    [InlineData("a: !custom \"v\"\n", "タグ")]
    [InlineData("a: \"1\"\n---\nb: \"2\"\n", "複数")]
    [InlineData("", "空")]
    public void Unsupported_yaml_features_are_rejected(string yaml, string word)
    {
        var e = Assert.Throws<YamlSyntaxException>(() => YamlCodec.Parse(yaml));
        Assert.Contains(word, e.Message);
    }

    [Fact]
    public void Broken_yaml_reports_a_line()
    {
        var e = Assert.Throws<YamlSyntaxException>(() => YamlCodec.Parse("ok: \"x\"\nbad: a: b\n"));
        Assert.Equal(2, e.Line);
        // 閉じ忘れは YamlDotNet が位置を返さないことがあるが、読めないことは必ず報告する
        Assert.Throws<YamlSyntaxException>(() => YamlCodec.Parse("a: [\"x\"\nb: \"y\"\n"));
    }

    [Fact]
    public void Writer_is_canonical()
    {
        var root = new YMap();
        root.Add("id", YScalar.Str("F2611_001"));
        root.Add("n", YScalar.Num(31));
        root.Add("flag", YScalar.Flag(true));
        root.Add("no", YScalar.Str("no"));                    // no は引用符つきで書かれ、読み戻しても文字列
        root.Add("memo", YScalar.Str("1 行目\n2 行目\n"));    // 複数行はブロック記法
        root.Add("empty", new YSeq());
        var list = new YSeq();
        var item = new YMap(); item.Add("by", YScalar.Str("u")); item.Add("at", YScalar.Null());
        list.Items.Add(item);
        root.Add("list", list);

        var text = YamlCodec.Write(root);
        Assert.DoesNotContain("\r", text);
        Assert.Contains("id: \"F2611_001\"\n", text);
        Assert.Contains("n: 31\n", text);
        Assert.Contains("no: \"no\"\n", text);
        Assert.Contains("memo: |", text);
        Assert.Contains("empty: []\n", text);
        Assert.Contains("  - by: \"u\"\n    at: null\n", text);
        Assert.True(YamlCodec.Parse(text).StructurallyEquals(root));
    }

    [Fact]
    public void Utf8_with_bom_is_accepted_and_invalid_bytes_are_rejected()
    {
        Assert.Equal("a: \"あ\"", YamlCodec.ToText([0xEF, 0xBB, 0xBF, .. "a: \"あ\""u8.ToArray()]));
        Assert.Throws<YamlSyntaxException>(() => YamlCodec.ToText([0x61, 0xFF, 0xFE]));
    }
}
