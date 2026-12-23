using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>
/// 0.85A（spec 04 §4.9 [仮案-73]）: 言語の境目の推定の結び付き（C# 以外は関数の切れ目と文字列の定数だけを読む）。
/// 架空の小さな題材: C# の Client（"hello"・"op"・"token" を送る）と、Java の橋渡し Bridge（同じ文字列を読む）、Kotlin の補助、テストの側の偽物。
/// </summary>
public class VerifyCrossLangTests
{
    static AnalysisSymbol Fn(string sym, string file, int from, int to) => new(sym, "関数", "p", file, null, "v1:0", null, null, [from, to]);

    static readonly string[] Client =
    [
        "namespace App;",                                              // 1
        "class Client {",                                              // 2
        "  public void Connect() {",                                   // 3
        "    Send(new { op = \"hello\", token = \"t\" }, \"op\", \"hello\", \"token\");", // 4
        "  }",                                                         // 5
        "  public void Other() { Log(\"id\", \"ok\"); }",              // 6
        "}",                                                           // 7
    ];

    static readonly string[] Bridge =
    [
        "package dev.x;",                                              // 1
        "public class Bridge {",                                       // 2
        "    private void serve(JSONObject o) throws IOException {",   // 3
        "        if (o.has(\"op\")) {",                                 // 4
        "            String t = o.optString(\"token\"); // } not counted", // 5
        "            reply(\"hello\", \"{\");",                         // 6
        "            Runnable r = new Runnable() { public void run() { } };", // 7
        "        }",                                                   // 8
        "    }",                                                       // 9
        "    static String str(JSONObject o, String key) {",           // 10
        "        return o.isNull(key) ? null : o.optString(key, null);", // 11
        "    }",                                                       // 12
        "}",                                                           // 13
    ];

    static readonly string[] Helper =
    [
        "package dev.x",                                               // 1
        "private fun ping(): String = \"ping\"",                        // 2
        "suspend fun loop(op: String) {",                              // 3
        "    if (op == \"op\") { send(\"token\") }",                    // 4
        "}",                                                           // 5
    ];

    static readonly string[] Tests =
    [
        "class BridgeTests {",                                         // 1
        "  [Fact] public void Serve() { Fake(\"op\", \"hello\", \"token\"); }", // 2
        "}",                                                           // 3
    ];

    static JsonNode Index() => JsonNode.Parse("""
        { "format": "statescope-index/1",
          "terminals": [ { "name": "ui", "adapter": "uia", "launch": { "file": "App.exe" }, "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] } ],
          "constraints": [], "agreements": [], "scenarios": [ { "id": "s", "launch": ["ui"], "steps": [] } ] }
        """)!;

    static VerifyModel Model()
    {
        var syms = new List<AnalysisSymbol>
        {
            Fn("M:App.Client.Connect", "App/Client.cs", 3, 5),
            Fn("M:App.Client.Other", "App/Client.cs", 6, 6),
            Fn("M:BridgeTests.Serve", "Tests/BridgeTests.cs", 2, 2),
        };
        var files = new Dictionary<string, string[]>
        {
            ["App/Client.cs"] = Client, ["android/src/dev/x/Bridge.java"] = Bridge, ["android/src/dev/x/Helper.kt"] = Helper, ["Tests/BridgeTests.cs"] = Tests,
        };
        var projects = new Dictionary<string, string> { ["App/App.csproj"] = "<Project/>", ["Tests/Tests.csproj"] = "<Project/>" };
        return VerifyEngine.Build(Index(), new AnalysisGraph(syms, [], [], [], []), new VerifySource(files, projects));
    }

    static VerifyAssessment Assess(VerifyModel m, params string[] units) =>
        VerifyEngine.Assess(m, new VerifyChange("k", "t", units), new Dictionary<string, RunSummary>());

    [Fact]
    public void Java_and_kotlin_functions_are_cut_by_braces_not_counting_strings_and_comments()
    {
        var u = Model().OtherUnits.Select(x => $"{x.Name}:{x.Start}-{x.End}:{x.Kind}").ToList();
        // serve: 文字列の "{" と注釈の "}" は数えない。無名クラスの run は外側に含める。if の行は関数にしない
        Assert.Equal(["Bridge.serve:3-9:java", "Bridge.str:10-12:java", "Helper.ping:2-2:kt", "Helper.loop:3-5:kt"], u);
    }

    [Fact]
    public void Links_need_two_shared_words_and_one_rare_word()
    {
        var m = Model();
        var serve = m.OtherUnits.Single(x => x.Name == "Bridge.serve");
        var link = Assert.Single(m.CrossLinks[serve], l => l.Other.Name == "Client.Connect");
        Assert.Equal(["hello", "op", "token"], link.Literals);
        Assert.Contains(m.CrossLinks[link.Other], l => l.Other == serve);                 // 両向き
        Assert.DoesNotContain(m.CrossLinks[serve], l => l.Other.Name == "Client.Other");  // 共有なし
        Assert.False(m.CrossLinks.ContainsKey(m.OtherUnits.Single(x => x.Name == "Bridge.str")));   // 文字列の定数が無い

        // ありふれた文字列だけの共有（全体で 5 部品以上）は結ばない
        VUnit Cs(string n) => new("A/A.cs", n, 1, 1, "cs", "A");
        var lines = new Dictionary<string, string[]> { ["A/A.cs"] = ["Use(\"id\", \"ok\");"], ["B/B.java"] = ["Use(\"id\", \"ok\");"] };
        var cs = Enumerable.Range(1, 5).Select(i => Cs($"A.F{i}")).ToList();
        var java = new VUnit("B/B.java", "B.g", 1, 1, "java");
        Assert.Empty(VerifyEngine.CrossLanguageLinks(cs, [java], lines));
        Assert.NotEmpty(VerifyEngine.CrossLanguageLinks(cs.Take(3).ToList(), [java], lines));   // 4 部品以下なら結ぶ
    }

    [Fact]
    public void A_change_on_one_side_names_the_other_side_but_not_the_tests()
    {
        var m = Model();
        var f = Assert.Single(Assess(m, "android/src/dev/x/Bridge.java|Bridge.serve").Findings, x => x.Kind == VerifyEngine.CrossLangKind);
        Assert.Contains("Bridge.serve ↔ App/Client.cs|Client.Connect", f.Detail);
        Assert.DoesNotContain("Helper.loop", f.Detail);             // 同じ言語どうしは結ばない（Connect を介した又の先も出さない）
        Assert.DoesNotContain("BridgeTests", f.Detail);             // テストの側は向こう側に数えない

        var g = Assert.Single(Assess(m, "App/Client.cs|Client.Connect").Findings, x => x.Kind == VerifyEngine.CrossLangKind);
        Assert.Contains("Client.Connect ↔ android/src/dev/x/Bridge.java|Bridge.serve", g.Detail);

        // 両側を変えた組は「両側を変えた」として挙げる。結び付きの無い変更は静か
        var both = Assert.Single(Assess(m, "App/Client.cs|Client.Connect", "android/src/dev/x/Bridge.java|Bridge.serve").Findings, x => x.Kind == VerifyEngine.CrossLangKind);
        Assert.Contains("両側を変えた", both.Detail);
        Assert.DoesNotContain(Assess(m, "App/Client.cs|Client.Other").Findings, x => x.Kind == VerifyEngine.CrossLangKind);
        Assert.DoesNotContain(Assess(m, "Tests/BridgeTests.cs|BridgeTests.Serve").Findings, x => x.Kind == VerifyEngine.CrossLangKind);

        // 差分の行（--diff）で Java の関数の中を変えたときも同じ
        var byLine = VerifyEngine.Assess(m, new VerifyChange("k", "t", [], ["android/src/dev/x/Bridge.java:5"]), new Dictionary<string, RunSummary>());
        Assert.Contains(byLine.Findings, x => x.Kind == VerifyEngine.CrossLangKind && x.Detail.Contains("Client.Connect"));
    }

    [Fact]
    public void Lines_in_java_functions_belong_to_a_unit()
    {
        var m = Model();
        Assert.Equal("Bridge.serve", VerifyEngine.AnyUnitAt(m, "android/src/dev/x/Bridge.java", 5)?.Name);
        Assert.Null(VerifyEngine.AnyUnitAt(m, "android/src/dev/x/Bridge.java", 1));
        Assert.Equal("Client.Connect", VerifyEngine.AnyUnitAt(m, "App/Client.cs", 4)?.Name);
    }
}
