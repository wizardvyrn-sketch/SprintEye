using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

public class LedgerCodecTests
{
    const string Ts = "created: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n";

    static (T? Value, List<Diag> Diags) Read<T>(string yaml, Func<YNode, string, List<Diag>, T?> read) where T : class
    {
        var d = new List<Diag>();
        return (read(YamlCodec.Parse(yaml), "x.yml", d), d);
    }

    static List<Diag> Feature(string yaml) => Read(yaml, LedgerCodec.ReadFeature).Diags;
    static string Messages(List<Diag> d) => string.Join("\n", d.Select(x => x.ToString()));

    // ---- サンプル台帳の往復 ----

    public static IEnumerable<object[]> SampleFiles() =>
        Directory.EnumerateFiles(TestSupport.SampleLedger, "*.yml", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("local.example.yml"))
            .Select(f => new object[] { Path.GetRelativePath(TestSupport.SampleLedger, f).Replace('\\', '/') });

    [Theory]
    [MemberData(nameof(SampleFiles))]
    public void Sample_files_round_trip(string rel)
    {
        var node = YamlCodec.Parse(File.ReadAllText(Path.Combine(TestSupport.SampleLedger, rel)));
        var d = new List<Diag>();
        YNode? written = rel switch
        {
            "ledger.yml" => LedgerCodec.ReadLedgerConfig(node, rel, d) is { } c ? LedgerCodec.Write(c) : null,
            "seq.yml" => LedgerCodec.ReadSeq(node, rel, d) is { } s ? LedgerCodec.Write(s) : null,
            _ when rel.StartsWith("features/") => LedgerCodec.ReadFeature(node, rel, d) is { } f ? LedgerCodec.Write(f) : null,
            _ when rel.StartsWith("tests/") => LedgerCodec.ReadTestItem(node, rel, d) is { } t ? LedgerCodec.Write(t) : null,
            _ when rel.StartsWith("changes/") => LedgerCodec.ReadChangeRequest(node, rel, d) is { } c ? LedgerCodec.Write(c) : null,
            _ => LedgerCodec.ReadDiscussion(node, rel, d) is { } q ? LedgerCodec.Write(q) : null,
        };
        Assert.True(d.Count == 0, Messages(d));
        Assert.NotNull(written);
        // 元と同じ内容（キーの順・書き方の違いは問わない）で、書いた結果を読み直しても書き直しても変わらない（差分が安定する）
        Assert.True(node.StructurallyEquals(written!), $"{rel}: 読んで書いた結果が元と違う");
        var text = YamlCodec.Write(written!);
        Assert.True(YamlCodec.Parse(text).StructurallyEquals(written!));
        Assert.Equal(text, YamlCodec.Write(YamlCodec.Parse(text)));
    }

    [Fact]
    public void Local_example_reads()
    {
        var d = new List<Diag>();
        var l = LedgerCodec.ReadLocalConfig(YamlCodec.Parse(File.ReadAllText(Path.Combine(TestSupport.SampleLedger, "local.example.yml"))), "local.yml", d);
        Assert.Empty(d);
        Assert.Equal("sample-user", l!.UserName);
        Assert.Equal("C:\\src\\FocusCoach", l.Roots["app"]);
    }

    // ---- 壊した例（スキーマ違反）----

    [Fact]
    public void Unknown_key_is_an_error_with_its_line()
    {
        var d = Feature($"id: \"F2611_001\"\nname: \"x\"\nstatus: \"有効\"\nstauts: \"有効\"\n{Ts}");
        var e = Assert.Single(d);
        Assert.Contains("未知の項目 'stauts'", e.Message);
        Assert.Equal(4, e.Line);
    }

    [Fact]
    public void Bad_enum_value_lists_the_allowed_values()
    {
        var d = Feature($"id: \"F2611_001\"\nname: \"x\"\nstatus: \"進行中\"\n{Ts}");
        Assert.Contains(d, x => x.Message.Contains("'進行中' は使えません") && x.Message.Contains("有効／廃止／統合済み"));
    }

    [Fact]
    public void Missing_required_key_is_reported()
    {
        var d = Feature($"id: \"F2611_001\"\nstatus: \"有効\"\n{Ts}");
        Assert.Contains(d, x => x.Message.Contains("必須の項目 'name'"));
    }

    [Fact]
    public void Unquoted_number_where_a_string_is_required_is_an_error()
    {
        var d = Feature($"id: \"F2611_001\"\nname: 31\nstatus: \"有効\"\n{Ts}");
        Assert.Contains(d, x => x.Path == "name" && x.Message.Contains("文字列で書いてください"));
    }

    [Theory]
    [InlineData("F11_001")]
    [InlineData("T2611_001")]
    [InlineData("f2611_001")]
    public void Bad_id_form_is_an_error(string id)
    {
        var d = Feature($"id: \"{id}\"\nname: \"x\"\nstatus: \"有効\"\n{Ts}");
        Assert.Contains(d, x => x.Path == "id" && x.Message.Contains("形が正しくありません"));
    }

    [Theory]
    [InlineData("status: \"統合済み\"\n", "merged_into")]
    [InlineData("status: \"廃止\"\n", "retired_reason")]
    public void Conditional_required_keys(string status, string needed)
    {
        var d = Feature($"id: \"F2611_001\"\nname: \"x\"\n{status}{Ts}");
        Assert.Contains(d, x => x.Message.Contains(needed));
    }

    [Fact]
    public void Timestamp_needs_an_offset()
    {
        var d = Feature("id: \"F2611_001\"\nname: \"x\"\nstatus: \"有効\"\ncreated: { by: \"u\", at: \"2026-11-05T16:00:00\" }\n");
        Assert.Contains(d, x => x.Path == "created.at");
    }

    [Fact]
    public void Item_conditional_rules_and_screening_rules()
    {
        string Cr(string body) => $"id: \"C2611_001\"\ntitle: \"t\"\nstatus: \"対応中\"\n{body}{Ts}";
        var item = "items:\n  - id: \"C2611_001-01\"\n    kind: \"変更箇所\"\n    summary: \"s\"\n    status: \"%S%\"\n    created: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n";
        var d1 = Read(Cr(item.Replace("%S%", "対象外")), LedgerCodec.ReadChangeRequest).Diags;
        Assert.Contains(d1, x => x.Message.Contains("reason"));
        var d2 = Read(Cr(item.Replace("%S%", "確認済み")), LedgerCodec.ReadChangeRequest).Diags;
        Assert.Contains(d2, x => x.Message.Contains("verified"));

        var scr = "screening:\n  - target: { feature: \"F2611_001\" }\n    decision: \"%D%\"\n    decided: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n";
        Assert.Contains(Read(Cr(scr.Replace("%D%", "対象外")), LedgerCodec.ReadChangeRequest).Diags, x => x.Message.Contains("reason"));
        Assert.Contains(Read(Cr(scr.Replace("%D%", "対象")), LedgerCodec.ReadChangeRequest).Diags, x => x.Message.Contains("item"));
        var two = "screening:\n  - target: { feature: \"F2611_001\", test: \"T2611_001\" }\n    decision: \"要調査\"\n    decided: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n";
        Assert.Contains(Read(Cr(two), LedgerCodec.ReadChangeRequest).Diags, x => x.Message.Contains("1 つだけ"));
    }

    [Fact]
    public void Closed_change_request_needs_closed_and_cancelled_needs_a_reason()
    {
        var d = Read($"id: \"C2611_001\"\ntitle: \"t\"\nstatus: \"完了\"\n{Ts}", LedgerCodec.ReadChangeRequest).Diags;
        Assert.Contains(d, x => x.Message.Contains("closed"));
        var d2 = Read($"id: \"C2611_001\"\ntitle: \"t\"\nstatus: \"中止\"\nclosed: {{ by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }}\n{Ts}", LedgerCodec.ReadChangeRequest).Diags;
        Assert.Contains(d2, x => x.Message.Contains("closed.reason"));
    }

    [Fact]
    public void Discussion_conditional_rules()
    {
        string Q(string status) => $"id: \"Q2611_001\"\ntitle: \"t\"\nstatus: \"{status}\"\n{Ts}";
        Assert.Contains(Read(Q("決定"), LedgerCodec.ReadDiscussion).Diags, x => x.Message.Contains("decision"));
        Assert.Contains(Read(Q("取り下げ"), LedgerCodec.ReadDiscussion).Diags, x => x.Message.Contains("withdrawn_reason"));
        Assert.Contains(Read(Q("保留"), LedgerCodec.ReadDiscussion).Diags, x => x.Message.Contains("deferred"));
    }

    [Fact]
    public void Ledger_config_rules()
    {
        List<Diag> L(string yaml) => Read(yaml, LedgerCodec.ReadLedgerConfig).Diags;
        Assert.Contains(L("schema: 2\nsystem: \"x\"\nroots:\n  - { name: \"a\", scm: \"git\" }\n"), x => x.Path == "schema");
        Assert.Contains(L("schema: 1\nsystem: \"x\"\nroots: []\n"), x => x.Path == "roots");
        Assert.Contains(L("schema: 1\nsystem: \"x\"\nroots:\n  - { name: \"a\", scm: \"git\" }\n  - { name: \"a\", scm: \"svn\" }\n"), x => x.Message.Contains("重複"));
        Assert.Contains(L("schema: 1\nsystem: \"x\"\nroots:\n  - { name: \"1a\", scm: \"git\" }\n"), x => x.Path == "roots[0].name");
        Assert.Contains(L("schema: 1\nsystem: \"x\"\nroots:\n  - { name: \"a\", scm: \"git\", lang: [\"cobol\"] }\n"), x => x.Message.Contains("cobol"));
        Assert.Contains(L("schema: 1\nsystem: \"x\"\nroots:\n  - { name: \"a\", scm: \"git\" }\nprefixes:\n  F: \"機能を上書き\"\n"), x => x.Message.Contains("固定"));
    }

    [Fact]
    public void Seq_rules()
    {
        List<Diag> S(string yaml) => Read(yaml, LedgerCodec.ReadSeq).Diags;
        Assert.Contains(S("counters:\n  F:\n    \"2611\": -1\n"), x => x.Message.Contains("0 以上"));
        Assert.Contains(S("counters:\n  FF:\n    \"2611\": 1\n"), x => x.Message.Contains("1 文字"));
        Assert.Contains(S("counters:\n  F:\n    \"26\": 1\n"), x => x.Message.Contains("YYMM"));
        Assert.Empty(S("counters:\n  F:\n    \"2611\": 12\ntemp_ids:\n  F2611_t3a9: \"F2611_013\"\n"));
    }

    [Fact]
    public void Object_with_errors_is_not_returned()
    {
        var (f, d) = Read($"id: \"F2611_001\"\nname: \"x\"\nstatus: \"x\"\n{Ts}", LedgerCodec.ReadFeature);
        Assert.Null(f);
        Assert.NotEmpty(d);
    }

    [Fact]
    public void Read_model_has_typed_values()
    {
        var (f, d) = Read($"id: \"F2611_001\"\nname: \"再開\"\nstatus: \"統合済み\"\nmerged_into: \"F2611_002\"\n{Ts}", LedgerCodec.ReadFeature);
        Assert.Empty(d);
        Assert.Equal(RecordStatus.Merged, f!.Status);
        Assert.Equal("F2611_002", f.MergedInto);
        Assert.Equal("統合済み", Jp.Name(f.Status));
    }
}
