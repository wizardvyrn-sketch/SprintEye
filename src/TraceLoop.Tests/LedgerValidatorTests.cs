using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

public class LedgerValidatorTests
{
    const string At = "2026-11-05T16:00:00+09:00";
    const string All99 = "  F:\n    \"2611\": 99\n  T:\n    \"2611\": 99\n  C:\n    \"2611\": 99\n  Q:\n    \"2611\": 99\n";

    static TempLedger Base() => new TempLedger().Seq(All99);

    static string Cr(string id = "C2611_001", string status = "対応中", string body = "") =>
        $"id: \"{id}\"\ntitle: \"t\"\nstatus: \"{status}\"\n{body}{TempLedger.Stamp}";

    static string Item(string id, string status, string extra = "") =>
        $"  - id: \"{id}\"\n    kind: \"変更箇所\"\n    summary: \"s\"\n    status: \"{status}\"\n{extra}    created: {{ by: \"u\", at: \"{At}\" }}\n";

    static string Q(string id, string status, string extra = "", string alts = "  - { id: \"Q2611_001-A\", summary: \"a\" }\n  - { id: \"Q2611_001-B\", summary: \"b\" }\n") =>
        $"id: \"{id}\"\ntitle: \"q\"\nstatus: \"{status}\"\nalternatives:\n{alts}{extra}{TempLedger.Stamp}";

    const string Decided = "decision: { alternative: \"Q2611_001-B\", by: \"u\", at: \"2026-11-06\" }\n";

    static List<Diag> Check(TempLedger l) => LedgerValidator.Check(LedgerStore.Load(l.Dir));
    static IEnumerable<Diag> Of(List<Diag> d, string code) => d.Where(x => x.Code == code);

    [Fact]
    public void Sample_ledger_has_no_errors_or_warnings()
    {
        var d = LedgerValidator.Check(LedgerStore.Load(TestSupport.SampleLedger));
        Assert.DoesNotContain(d, x => x.Severity != Severity.Info);
        Assert.Contains(d, x => x.Code == "I_BLOCKED");
    }

    [Fact]
    public void Missing_ledger_yml()
    {
        using var l = new TempLedger(withBase: false);
        var d = Check(l);
        Assert.Contains(d, x => x.Code == "E_YAML" && x.File == "ledger.yml");
    }

    [Fact]
    public void Newer_schema_is_read_only_and_not_interpreted()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("ledger.yml", "schema: 2\nsystem: \"x\"\nfuture_key: \"?\"\nroots: []\n");
        var snap = LedgerStore.Load(l.Dir);
        var d = LedgerValidator.Check(snap);
        Assert.True(snap.NewerSchema);
        Assert.Single(d, x => x.Code == "W_SCHEMA_NEWER");
        Assert.DoesNotContain(d, x => x.Severity == Severity.Error);
    }

    [Fact]
    public void Unreadable_file_is_reported_and_other_files_are_still_checked()
    {
        using var l = Base();
        l.Write("features/F2611_001.yml", "id: \"F2611_001\"\nname: [\"x\"\n");                // 読めない
        l.Write("changes/C2611_001.yml", Cr(body: "questions: [\"Q2611_050\"]\n"));              // 別のファイルの誤り
        var d = Check(l);
        Assert.Contains(d, x => x.Code == "E_YAML" && x.File == "features/F2611_001.yml" && x.Line >= 1);
        Assert.Contains(d, x => x.Code == "E_REF" && x.Message.Contains("Q2611_050"));
    }

    [Fact]
    public void Unreadable_file_does_not_cause_missing_id_cascade()
    {
        using var l = Base();
        l.Write("features/F2611_001.yml", "id: [broken\n");
        l.Write("tests/T2611_001.yml", $"id: \"T2611_001\"\nfeature: \"F2611_001\"\naspect: \"分岐\"\nstatement: \"s\"\nstatus: \"有効\"\n{TempLedger.Stamp}");
        var d = Check(l);
        Assert.DoesNotContain(d, x => x.Code == "E_REF");
    }

    [Fact]
    public void Reference_to_missing_ids()
    {
        using var l = Base();
        l.Write("changes/C2611_001.yml", Cr(body: "starts:\n  - { kind: \"機能\", feature: \"F2611_077\" }\nquestions: [\"Q2611_050\"]\nitems:\n"
            + Item("C2611_001-01", "未着手", "    function: \"F2611_078\"\n    test: \"T2611_079\"\n    waiting_for: [\"Q2611_051\"]\n")));
        var d = Of(Check(l), "E_REF").Select(x => x.Message).ToList();
        foreach (var id in new[] { "F2611_077", "Q2611_050", "F2611_078", "T2611_079", "Q2611_051" }) Assert.Contains(d, m => m.Contains(id));
    }

    [Fact]
    public void File_name_and_id_must_match_and_ids_must_not_repeat()
    {
        using var l = Base();
        l.Write("features/F2611_001.yml", "id: \"F2611_002\"\nname: \"x\"\nstatus: \"有効\"\n" + TempLedger.Stamp);
        l.Write("features/notanid.yml", "id: \"F2611_003\"\n");
        var d = Check(l);
        Assert.Contains(d, x => x.Code == "E_ID" && x.Message.Contains("ファイル名の ID"));
        Assert.Contains(d, x => x.Code == "E_ID" && x.Message.Contains("ID の形ではありません"));
    }

    [Fact]
    public void Seq_behind_the_highest_id_is_an_error()
    {
        using var l = new TempLedger().Seq("  F:\n    \"2611\": 1\n").Feature("F2611_005");
        var e = Assert.Single(Of(Check(l), "E_ID"));
        Assert.Contains("F2611_005", e.Message);
        Assert.Contains("seq.yml", e.File);
    }

    [Fact]
    public void Decided_by_must_be_the_adopted_alternative_of_a_decided_discussion()
    {
        using var l = Base();
        l.Write("discussions/Q2611_001.yml", Q("Q2611_001", "案提示・決定待ち"));
        l.Write("changes/C2611_001.yml", Cr(body: "items:\n" + Item("C2611_001-01", "実装済み", "    decided_by: \"Q2611_001-B\"\n")));
        Assert.Contains(Check(l), x => x.Code == "E_RULE" && x.Path == "items[0].decided_by");

        l.Write("discussions/Q2611_001.yml", Q("Q2611_001", "決定", Decided.Replace("-B", "-A")));   // 別の案が採用された
        Assert.Contains(Check(l), x => x.Code == "E_RULE" && x.Path == "items[0].decided_by");

        l.Write("discussions/Q2611_001.yml", Q("Q2611_001", "決定", Decided));                       // 一致
        Assert.DoesNotContain(Check(l), x => x.Code == "E_RULE");
    }

    [Fact]
    public void Waiting_item_whose_discussion_was_decided_is_a_release_miss()
    {
        using var l = Base();
        l.Write("discussions/Q2611_001.yml", Q("Q2611_001", "決定", Decided));
        l.Write("changes/C2611_001.yml", Cr(body: "items:\n" + Item("C2611_001-01", "協議待ち", "    waiting_for: [\"Q2611_001\"]\n")
            + Item("C2611_001-02", "未着手", "    waiting_for: [\"Q2611_001\"]\n")));
        var d = Check(l);
        Assert.Single(Of(d, "W_RELEASE"));
        Assert.Single(Of(d, "I_DECIDED_NOT_STARTED"));
    }

    [Fact]
    public void Analysis_run_and_screening_rules()
    {
        using var l = Base();
        string Run(int n, string level) => $"  - run: {n}\n    at: \"{At}\"\n    by: \"u\"\n    source: {{ root: \"app\", vcs: \"git\", tree: \"v1:0f3a9c51d2e8\" }}\n    analyzer: {{ id: \"a\", version: \"1\" }}\n"
            + $"    rules: {{ profile: \"default/1\", params: \"v1:5a1c0e77b2d4\" }}\n    input: {{ level: \"{level}\", calls: 10, unresolved_calls: 1 }}\n    result: {{ candidates: 5, shown: 5, digest: \"v1:9be4417cd002\" }}\n";
        string Scr(string target, string extra) => $"  - target: {target}\n{extra}    decision: \"要調査\"\n    decided: {{ by: \"u\", at: \"{At}\" }}\n";
        l.Feature("F2611_001");
        l.Write("changes/C2611_001.yml", Cr(body: "analysis_runs:\n" + Run(1, "低下") + Run(3, "良好") + "screening:\n"
            + Scr("{ feature: \"F2611_001\" }", "    run: 1\n")      // 入力の品質が低下の実行
            + Scr("{ feature: \"F2611_001\" }", "    run: 9\n")      // 無い実行
            + "  - target: { feature: \"F2611_001\" }\n    item: \"C2611_001-09\"\n    decision: \"対象\"\n    decided: { by: \"u\", at: \"" + At + "\" }\n"));
        var d = Check(l);
        Assert.Contains(d, x => x.Code == "E_RULE" && x.Path == "analysis_runs[1].run");                // 1, 3: 欠番
        Assert.Contains(d, x => x.Code == "W_INPUT");
        Assert.Contains(d, x => x.Code == "E_REF" && x.Message.Contains("run=9"));
        Assert.Contains(d, x => x.Code == "E_REF" && x.Message.Contains("C2611_001-09"));
    }

    [Fact]
    public void Closing_without_the_completion_condition_needs_forced()
    {
        using var l = Base();
        string closed(string forced) => $"closed: {{ by: \"u\", at: \"{At}\"{forced} }}\n";
        l.Write("changes/C2611_001.yml", Cr(status: "完了", body: "items:\n" + Item("C2611_001-01", "実装済み") + closed("")));
        Assert.Contains(Check(l), x => x.Code == "E_RULE" && x.Path == "closed");
        l.Write("changes/C2611_001.yml", Cr(status: "完了", body: "items:\n" + Item("C2611_001-01", "実装済み") + closed(", forced: true, reason: \"r\"")));
        Assert.DoesNotContain(Check(l), x => x.Code == "E_RULE");
    }

    [Fact]
    public void Item_and_alternative_ids_must_belong_to_their_parent_and_be_unique()
    {
        using var l = Base();
        l.Write("changes/C2611_001.yml", Cr(body: "items:\n" + Item("C2611_001-01", "未着手") + Item("C2611_001-01", "未着手") + Item("C2611_002-01", "未着手")));
        l.Write("discussions/Q2611_001.yml", Q("Q2611_001", "未回答", alts: "  - { id: \"Q2611_001-A\", summary: \"a\" }\n  - { id: \"Q2611_009-B\", summary: \"b\" }\n"));
        var d = Of(Check(l), "E_ID").Select(x => x.Message).ToList();
        Assert.Contains(d, m => m.Contains("重複"));
        Assert.Contains(d, m => m.Contains("C2611_002-01") && m.Contains("親"));
        Assert.Contains(d, m => m.Contains("Q2611_009-B") && m.Contains("親"));
    }

    [Fact]
    public void Active_records_pointing_at_retired_or_merged_features_get_a_warning()
    {
        using var l = Base();
        l.Write("features/F2611_001.yml", $"id: \"F2611_001\"\nname: \"x\"\nstatus: \"統合済み\"\nmerged_into: \"F2611_002\"\n{TempLedger.Stamp}");
        l.Feature("F2611_002");
        l.Write("tests/T2611_001.yml", $"id: \"T2611_001\"\nfeature: \"F2611_001\"\naspect: \"分岐\"\nstatement: \"s\"\nstatus: \"有効\"\n{TempLedger.Stamp}");
        var w = Assert.Single(Of(Check(l), "W_RETIRED"));
        Assert.Contains("F2611_002", w.Message);
    }

    [Fact]
    public void Leftover_journal_and_tmp_files_are_reported()
    {
        using var l = Base();
        l.Write("journal/op1/new.yml", "x");                    // 確定前（manifest なし）
        l.Write("journal/op2/manifest.json", "{}");             // 確定済み
        l.Write("features/.F2611_001.yml.tmp", "x");
        var d = Check(l);
        Assert.Equal(2, Of(d, "W_JOURNAL").Count());
        Assert.Contains(Of(d, "W_JOURNAL"), x => x.Message.Contains("確定済み"));
        Assert.Single(Of(d, "W_TMP"));
    }

    [Fact]
    public void Features_without_tests_are_listed_as_info()
    {
        using var l = Base();
        l.Feature("F2611_001");
        var d = Check(l);
        Assert.Contains(d, x => x.Code == "I_NO_TEST" && x.Severity == Severity.Info);
        Assert.DoesNotContain(d, x => x.Severity != Severity.Info);
    }

    [Fact]
    public void Diagnostics_never_contain_titles_or_notes()
    {
        using var l = Base();
        l.Write("changes/C2611_001.yml", Cr(body: "background: \"秘密の背景\"\nquestions: [\"Q2611_050\"]\n").Replace("title: \"t\"", "title: \"秘密の題名\""));
        var text = string.Join("\n", Check(l).Select(x => x.ToString()));
        Assert.DoesNotContain("秘密", text);
    }
}
