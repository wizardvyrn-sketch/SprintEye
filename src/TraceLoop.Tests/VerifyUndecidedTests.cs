using System.Text.Json.Nodes;
using TraceLoop.Cli;
using TraceLoop.Core.Index;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>0.90A [仮案-80]: 読めない・結び付けられない変更を「流すシナリオなし」と言わない。解析の対象が無いときの表示、取り込みの key でのアイテムの指定。架空の題材だけ。</summary>
public class VerifyUndecidedTests
{
    static async Task<(int Code, string Out, string Err)> Run(string cwd, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await TraceApp.RunAsync(args, o, e, k => k == "TRACELOOP_LOG" ? "off" : null, cwd);
        return (code, o.ToString(), e.ToString());
    }

    static JsonNode Index(string serverFile) => JsonNode.Parse($$"""
        { "format": "statescope-index/1",
          "terminals": [
            { "name": "server", "adapter": "log", "launch": { "file": "{{serverFile}}" }, "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] },
            { "name": "api", "adapter": "http", "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] },
            { "name": "web", "adapter": "web", "launch": { "urlPath": "/" }, "elements": [ { "key": "go", "implicit": true } ],
              "states": [ { "name": "Ready", "elements": ["go"] } ], "forbidden": [], "events": [], "dialogs": [] } ],
          "constraints": [], "agreements": [],
          "scenarios": [
            { "id": "b-open", "launch": ["server", "web"], "steps": [ { "path": "1", "on": "web", "reach": { "terminal": "web", "state": "Ready" } } ] },
            { "id": "a-close", "launch": ["server", "web"], "steps": [] },
            { "id": "z-explore", "skip": true, "launch": ["server", "web"], "steps": [] } ] }
        """)!;

    /// <summary>server=Srv.exe なら C# のサーバー（場所が分かる）、python.exe なら分からない。</summary>
    static VerifyModel Model(string serverFile = "Srv.exe") => VerifyEngine.Build(Index(serverFile),
        new AnalysisGraph([new AnalysisSymbol("Srv.Store.Save(int)", "関数", null, "Srv/Store.cs", "Srv.Store", "v1:000000000001", 10, null, [3, 5], null, null, null, null, null)], [], [], [], []),
        new VerifySource(new Dictionary<string, string[]>
        {
            ["Srv/Store.cs"] = ["class Store", "{", "  void Save(int x) {", "    _x = x;", "  }", "}", "enum Color", "{", "  Red,", "}"],
            ["Srv/www/index.html"] = ["<button data-testid=\"go\">", "<script>", "function go() { }", "</script>"],
        }, new Dictionary<string, string> { ["Srv/Srv.csproj"] = "<Project/>" }));

    static VerifyAssessment Assess(VerifyModel m, string[]? units = null, string[]? lines = null, string[]? files = null) =>
        VerifyEngine.Assess(m, new VerifyChange("c", "", units ?? [], lines, Files: files), new Dictionary<string, RunSummary>());

    static string[] Reasons(VerifyAssessment a) => [.. a.Findings.Where(f => f.Kind == VerifyEngine.UndecidedKind).Select(f => f.Detail)];

    [Theory]
    [InlineData("Srv/www/app.js:3")]        // 未対応の言語
    [InlineData("Srv/New.cs:3")]            // 解析の後にできた C#
    public void A_code_file_that_was_not_read_advises_every_scenario_but_the_skipped(string line)
    {
        var a = Assess(Model(), lines: [line]);
        Assert.Contains(line.Split(':')[0], Assert.Single(Reasons(a)));
        Assert.Equal(["a-close", "b-open"], a.Fallback);
        Assert.Equal(a.Fallback, a.Advised);
        Assert.Empty(a.Plan);                       // 絞った結果は変えない
        Assert.Empty(a.Excess);                     // 「流さなくてよい」とは言わない
        Assert.DoesNotContain(a.Findings, f => f.Kind is "確認点なし" or "実行するシナリオなし");
        Assert.Empty(VerifyCr.ItemsFor(a, []));     // 足りない確認として開発アイテムにしない
    }

    [Theory]
    [InlineData("README.md:1")]             // 文書
    [InlineData("Srv/www/site.css:1")]      // 設定・見た目（照合の外として名前だけ出す）
    [InlineData("tools/make.py:3")]         // 動かすプログラムのフォルダの外の道具
    [InlineData("Srv/tests/test_app.py:3")]
    [InlineData("Srv/www/app.test.js:3")]
    [InlineData("Srv/www/types.d.ts:3")]
    [InlineData("Srv/Store.cs:7")]          // 読んだファイルの型の宣言の行（ほかに変えた部品がある）
    public void Files_that_do_not_change_the_program_are_not_undecided(string line)
    {
        var a = Assess(Model(), units: ["Srv/Store.cs|Store.Save"], lines: [line]);
        Assert.Empty(Reasons(a));
        Assert.Null(a.Fallback);
    }

    [Fact]
    public void An_unread_file_next_to_a_known_change_is_still_reported()
    {
        var a = Assess(Model(), units: ["Srv/www/index.html|go"], lines: ["Srv/www/app.js:3"]);
        Assert.Single(Reasons(a));
        Assert.Equal(["a-close", "b-open"], a.Advised);
    }

    [Fact]
    public void Lines_that_hit_no_unit_are_undecided_only_when_nothing_else_changed()
    {
        Assert.Contains("Srv/Store.cs:9", Assert.Single(Reasons(Assess(Model(), lines: ["Srv/Store.cs:9"]))));      // 列挙型の値だけの変更
        Assert.Empty(Reasons(Assess(Model(), lines: ["Srv/Store.cs:9", "Srv/Store.cs:4"])));
        Assert.Empty(Reasons(Assess(Model(), lines: ["Srv/Store.cs:8"])));                                             // 括弧だけの行
    }

    [Fact]
    public void A_file_of_constants_is_told_apart_from_a_new_file_and_a_version_bump_is_ignored()
    {
        var d = Directory.CreateTempSubdirectory("tl-const").FullName;
        try
        {
            void W(string rel, string text) { var p = Path.Combine(d, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
            W("Srv/Srv.csproj", "<Project/>"); W("Srv/Store.cs", "class Store\n{\n  void Save(int x) {\n    _x = x;\n  }\n}\n");
            W("Srv/Info.cs", "static class Info\n{\n  public const string Version = \"1.2A\";\n}\n"); W("Srv/Fresh.cs", "class Fresh\n{\n  void Go() { Run(); }\n}\n");
            var g = new AnalysisGraph([new AnalysisSymbol("Srv.Store.Save(int)", "関数", null, "Srv/Store.cs", "Srv.Store", "v1:000000000001", 10, null, [3, 5], null, null, null, null, null)], [], [], [], []);
            var m = VerifyEngine.Build(Index("Srv.exe"), g, VerifyLoader.LoadSource(d, g));
            Assert.Equal(["Srv/Info.cs"], m.FunctionlessCs);
            Assert.Contains("部品に分けて読めない", Assert.Single(Reasons(Assess(m, lines: ["Srv/Fresh.cs:3", "Srv/Store.cs:4"]))));
            Assert.Contains("どの部品にも当たらない", Assert.Single(Reasons(Assess(m, lines: ["Srv/Info.cs:3"]))));       // 定数だけの変更
            Assert.Empty(Reasons(Assess(m, lines: ["Srv/Info.cs:3", "Srv/Store.cs:4"])));                                // 関数の変更と一緒なら、そちらで見る
            Assert.Empty(Reasons(VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["Srv/Info.cs:3"], VersionOnly: ["Srv/Info.cs"]), new Dictionary<string, RunSummary>())));
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void A_name_that_is_not_in_the_analysis_is_undecided()
    {
        Assert.Contains("Store.Gone", Assert.Single(Reasons(Assess(Model(), units: ["Srv/Store.cs|Store.Gone"]))));
        Assert.Empty(Reasons(Assess(Model(), units: ["Srv/Store.cs|Store.Save"])));
    }

    [Fact]
    public void A_removed_file_counts_and_an_empty_change_does_not()
    {
        Assert.Single(Reasons(Assess(Model(), files: ["Srv/www/old.js"])));
        Assert.Empty(Reasons(Assess(Model())));
        var files = VerifyDiff.Parse("diff --git a/Srv/www/old.js b/Srv/www/old.js\ndeleted file mode 100644\n--- a/Srv/www/old.js\n+++ /dev/null\n@@ -1 +0,0 @@\n-x();\n"
            + "diff --git a/Srv/Old.cs b/Srv/Old.cs\ndeleted file mode 100644\n--- a/Srv/Old.cs\n+++ /dev/null\n@@ -1 +0,0 @@\n-class Old { }\n");
        Assert.Equal(["Srv/www/old.js"], VerifyDiff.ToChange("d", "", null, files).Files);
    }

    [Fact]
    public void A_terminal_whose_source_folder_is_unknown_makes_unlinked_units_undecided()
    {
        var m = Model("python.exe");
        Assert.Equal(["server", "web"], m.UnlocatedTerminals);          // 読むだけのデータ源（api）は数えない
        Assert.Contains("server, web", Assert.Single(Reasons(Assess(m, units: ["Srv/www/index.html|go"]))));
        Assert.Single(Reasons(Assess(m, lines: ["tools/make.py:3"])));   // どこが動くプログラムか分からないので、道具とは言い切れない
        Assert.Empty(Model().UnlocatedTerminals);
    }

    [Fact]
    public async Task Plan_prints_every_scenario_and_says_why()
    {
        var d = Directory.CreateTempSubdirectory("tl-undecided").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "src", ".venv", "lib"));
            File.WriteAllText(Path.Combine(d, "src", "server.py"), "x = 1\n"); File.WriteAllText(Path.Combine(d, "src", "app.js"), "x();\n");
            File.WriteAllText(Path.Combine(d, "src", "Bridge.java"), "class Bridge {\n  int serve(String s) {\n    return 1;\n  }\n}\n");
            File.WriteAllText(Path.Combine(d, "src", ".venv", "lib", "dep.py"), "x = 1\n"); File.WriteAllText(Path.Combine(d, "src", ".venv", "lib", "dep.html"), "<p>\n");
            File.WriteAllText(Path.Combine(d, "index.json"), Index("python.exe").ToJsonString());
            var led = Path.Combine(d, "led");
            Assert.Equal(TraceApp.Ok, (await Run(d, "init", "--system", "t", "--root", "app=" + Path.Combine(d, "src"), "--user", "t", "--ledger", led)).Code);
            var (c1, o1, _) = await Run(d, "scan", "--reverse", "--ledger", led);
            Assert.Equal(TraceApp.Ok, c1);
            Assert.Contains("解析の設定に入っていない言語のファイル: .java 1・.js 1・.py 1", o1);        // 仮想環境の中は数えない
            Assert.Contains("入力の品質 対象なし", o1);
            Assert.DoesNotContain("良好", o1);
            Assert.DoesNotContain("良好", (await Run(d, "scan", "--reverse", "--ledger", led)).Out);   // 2 回目（飛ばしたとき）も
            var (c2, o2, e2) = await Run(d, "verify", "plan", "--index", "index.json", "--line", "app.js:1", "--ledger", led);
            Assert.Equal(TraceApp.Ok, c2);
            Assert.Contains("--scenario a-close,b-open", o2);
            Assert.Contains("判断できない変更があるので", e2);
            var (_, o3, _) = await Run(d, "verify", "check", "--index", "index.json", "--fn", "Typo.Name", "--ledger", led);
            Assert.Contains("全シナリオ（2 本）を勧めます: a-close b-open", o3);
            Assert.DoesNotContain("流さなくてよい", o3);
            Assert.Contains("部品 0・", o3);                                                      // 仮想環境の .html を部品にしない
            var (_, o4, e4) = await Run(d, "verify", "check", "--index", "index.json", "--fn", "Bridge.serve", "--ledger", led);
            Assert.Contains("Java・Kotlin の関数は", o4);                                            // 名前は見つかっている（「見つからない」と言わない）
            Assert.DoesNotContain("解析の結果に見つからない", o4);
            Assert.DoesNotContain("部品が見つからない名前", e4);
            Assert.Contains("流すシナリオはありません", (await Run(d, "verify", "plan", "--index", "index.json", "--line", "README.md:1", "--ledger", led)).Out);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public async Task Items_can_be_named_by_their_import_key()
    {
        var d = Directory.CreateTempSubdirectory("tl-key").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(d, "src"));
            var led = Path.Combine(d, "led");
            await Run(d, "init", "--system", "t", "--root", "app=" + Path.Combine(d, "src"), "--user", "t", "--ledger", led);
            File.WriteAllText(Path.Combine(d, "in.yml"), """
                format: "traceloop-import/1"
                root: "app"
                changes:
                  - key: "ext-1"
                    title: "一つ目"
                    items:
                      - { key: "only", summary: "一つだけの key" }
                      - { key: "same", summary: "重なる key の一つ目" }
                """);
            File.WriteAllText(Path.Combine(d, "in2.yml"), """
                format: "traceloop-import/1"
                root: "app"
                changes:
                  - key: "ext-2"
                    title: "二つ目"
                    items:
                      - { key: "same", summary: "重なる key の二つ目" }
                """);
            foreach (var f in new[] { "in.yml", "in2.yml" })   // key は 1 つのファイルの中では一意。別のファイルとは重なりうる
            {
                var (ci, oi, ei) = await Run(d, "import", f, "--ledger", led);
                Assert.True(ci == TraceApp.Ok, oi + ei);
            }
            var id = LedgerStore.Load(led).ChangeRequests.Values.SelectMany(c => c.Items).Single(i => i.ImportKey == "only").Id;
            Assert.Contains(id, (await Run(d, "item", "status", "only", "実装済み", "--ledger", led)).Out);
            Assert.Contains(id, (await Run(d, "item", "verify", "only", "--method", "レビュー", "--ledger", led)).Out);
            var dup = await Run(d, "item", "status", "same", "実装済み", "--ledger", led);
            Assert.Equal(TraceApp.Usage, dup.Code);
            Assert.Contains("2 件あります", dup.Err);
            Assert.Contains("-02", dup.Err);
            var none = await Run(d, "qa", "wait", "nothing", "Q2611_001", "--ledger", led);
            Assert.Equal(TraceApp.Usage, none.Code);
            Assert.Contains("見つかりません", none.Err);
            Assert.All(LedgerStore.Load(led).ChangeRequests.Values.SelectMany(c => c.Items).Where(i => i.ImportKey == "same"), i => Assert.Equal(ItemStatus.NotStarted, i.Status));
        }
        finally { Directory.Delete(d, true); }
    }
}
