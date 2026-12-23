using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>
/// 0.84A（spec 04 §4.9 [仮案-71]）: 単体テストの届き方を「足りない確認」に出す。
/// 架空の小さな題材: 画面 Ui（OnGo が HTTP でサーバーへ）、サーバー Srv（Store が interface IStore を実装）、テスト Tests（OnGo を呼ぶテスト・偽物 FakeStore）。
/// 題材の元: StateScope の Android 対応で、単体テストをすり抜けた 2 件はどちらもテストが届かない関数の中だった（docs/review/impact-analysis-enhancement-study-2026-12-20.md）。
/// </summary>
public class VerifyTestReachTests
{
    static AnalysisSymbol Fn(string sym, string file, int from, int to) => new(sym, "関数", "p", file, null, "v1:0", null, null, [from, to]);

    static readonly string[] Ui =
    [
        "namespace Ui;",                                   // 1
        "class MainWindow {",                              // 2
        "  public void OnGo() {",                          // 3
        "    Post(\"/api/register\");",                    // 4  HTTP の経路 → サーバー（プロセスをまたぐ: 単体テストは通らない）
        "  }",                                             // 5
        "}",                                               // 6
    ];

    static readonly string[] Srv =
    [
        "var app = Build();",                              // 1
        "app.MapPost(\"/api/register\", () => new Store().Register());", // 2
        "public interface IStore { void Register(); }",    // 3
        "class Store : IStore, IDisposable {",             // 4
        "  public void Register() { Save(); }",            // 5
        "  void Save() { }",                               // 6
        "  public void Dispose() { }",                     // 7
        "}",                                               // 8
    ];

    static readonly string[] Tests =
    [
        "namespace Tests;",                                // 1
        "public class UiTests {",                          // 2
        "  [Fact]",                                        // 3
        "  public void Go_posts() {",                      // 4
        "    new MainWindow().OnGo();",                    // 5
        "  }",                                             // 6
        "}",                                               // 7
        "class FakeStore : IStore, IDisposable {",         // 8
        "  public void Register() { }",                    // 9
        "  public void Dispose() { }",                     // 10
        "}",                                               // 11
    ];

    static JsonNode Index() => JsonNode.Parse("""
        { "format": "statescope-index/1",
          "terminals": [ { "name": "ui", "adapter": "uia", "launch": { "file": "Ui.exe" }, "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] } ],
          "constraints": [], "agreements": [], "scenarios": [ { "id": "s", "launch": ["ui"], "steps": [] } ] }
        """)!;

    static VerifyModel Model(bool withTests = true)
    {
        var syms = new List<AnalysisSymbol>
        {
            Fn("M:Ui.MainWindow.OnGo", "Ui/MainWindow.cs", 3, 5),
            new("M:Program.<Main>$(System.String[])", "関数", "p", "Srv/Program.cs", null, "v1:0", null, null, null),
            Fn("M:Store.Register", "Srv/Program.cs", 5, 5),
            Fn("M:Store.Save", "Srv/Program.cs", 6, 6),
            Fn("M:Store.Dispose", "Srv/Program.cs", 7, 7),
        };
        var files = new Dictionary<string, string[]> { ["Ui/MainWindow.cs"] = Ui, ["Srv/Program.cs"] = Srv };
        var projects = new Dictionary<string, string> { ["Ui/Ui.csproj"] = "<Project/>", ["Srv/Srv.csproj"] = "<Project/>" };
        if (withTests)
        {
            syms.Add(Fn("M:Tests.UiTests.Go_posts", "Tests/UiTests.cs", 4, 6));
            syms.Add(Fn("M:FakeStore.Register", "Tests/UiTests.cs", 9, 9));
            syms.Add(Fn("M:FakeStore.Dispose", "Tests/UiTests.cs", 10, 10));
            files["Tests/UiTests.cs"] = Tests;
            projects["Tests/Tests.csproj"] = "<Project/>";
        }
        // 解析の呼び出し: テスト → OnGo、Register → Save（テストの側が無ければテストの辺も無い）
        var calls = new List<AnalysisCall> { new("M:Store.Register", "M:Store.Save", "確実", "call", 1) };
        if (withTests) calls.Add(new("M:Tests.UiTests.Go_posts", "M:Ui.MainWindow.OnGo", "確実", "call", 1));
        return VerifyEngine.Build(Index(), new AnalysisGraph(syms, [], calls, [], []), new VerifySource(files, projects));
    }

    static VerifyAssessment Assess(VerifyModel m, params string[] units) =>
        VerifyEngine.Assess(m, new VerifyChange("k", "t", units), new Dictionary<string, RunSummary>());

    [Fact]
    public void Test_functions_side_and_reach_are_found()
    {
        var t = Model().Tests;
        Assert.Equal(1, t.Roots);
        Assert.Contains(t.Reached, u => u.Name == "MainWindow.OnGo");
        Assert.DoesNotContain(t.Reached, u => u.Name == "Store.Register");      // HTTP の辺（プロセスをまたぐ）はたどらない
        Assert.Contains(t.Side, u => u.Name == "FakeStore.Register");             // テストのプロジェクトの偽物はテストの側
        Assert.Equal(["FakeStore"], t.FakesByInterface["IStore"]);
        Assert.False(t.FakesByInterface.ContainsKey("IDisposable"));             // 解析したソースで宣言していない interface は手掛かりにしない
    }

    [Fact]
    public void An_unreached_change_is_a_missing_check_with_the_fake_noted()
    {
        var a = Assess(Model(), "Srv/Program.cs|Store.Register");
        var f = Assert.Single(a.Findings, x => x.Kind == VerifyEngine.TestReachKind);
        Assert.Equal("Store.Register", f.Point);
        Assert.Contains("FakeStore", f.Detail);
        Assert.Contains("本物の Store は通らない", f.Detail);
        Assert.DoesNotContain("IDisposable", f.Detail);

        // 開発アイテムの提案（--apply）: 追加テスト。同じ要約が既にあれば足さない
        var p = Assert.Single(VerifyCr.ItemsFor(a, []), x => x.Reason == VerifyEngine.TestReachKind);
        Assert.Equal(ItemKind.AddTest, p.Kind);
        Assert.Contains("Store.Register", p.Summary);
        Assert.DoesNotContain(VerifyCr.ItemsFor(a, [new DevItem { Id = "C2611_001-01", Kind = ItemKind.AddTest, Summary = p.Summary, Status = ItemStatus.NotStarted }]),
            x => x.Reason == VerifyEngine.TestReachKind);
    }

    [Fact]
    public void Reached_changes_test_side_changes_and_projects_without_tests_are_quiet()
    {
        Assert.DoesNotContain(Assess(Model(), "Ui/MainWindow.cs|MainWindow.OnGo").Findings, x => x.Kind == VerifyEngine.TestReachKind);
        Assert.DoesNotContain(Assess(Model(), "Tests/UiTests.cs|FakeStore.Register").Findings, x => x.Kind == VerifyEngine.TestReachKind);
        // テストの関数が 1 本も無い題材は、届き方を見ない（CLI はそう書く）
        var none = Model(withTests: false);
        Assert.Equal(0, none.Tests.Roots);
        Assert.DoesNotContain(Assess(none, "Srv/Program.cs|Store.Register").Findings, x => x.Kind == VerifyEngine.TestReachKind);
        // 届く部品と届かない部品を一緒に変えたら、届かない方だけを挙げる
        var mixed = Assert.Single(Assess(Model(), "Ui/MainWindow.cs|MainWindow.OnGo", "Srv/Program.cs|Store.Save").Findings, x => x.Kind == VerifyEngine.TestReachKind);
        Assert.Equal("Store.Save", mixed.Point);
    }

    [Fact]
    public void Only_attributes_right_above_a_declaration_make_a_test_function()
    {
        // 1 行のテストの直後の補助の関数は、前の関数の [Fact] を拾ってテストの関数にしない
        string[] text =
        [
            "class T {",                                   // 1
            "  [Fact] public void A() { }",                // 2
            "  void Helper() { }",                         // 3
            "  [Theory]",                                  // 4
            "  // note",                                   // 5
            "  [InlineData(1)]",                           // 6
            "  public void B(int x) { }",                  // 7
            "}",                                           // 8
        ];
        VUnit U(string n, int a, int b) => new("Tests/T.cs", n, a, b, "cs", "Tests");
        var units = new List<VUnit> { U("T.A", 2, 2), U("T.Helper", 3, 3), U("T.B", 7, 7) };
        var t = VerifyEngine.ComputeTestReach(units, [], [], new Dictionary<string, string[]> { ["Tests/T.cs"] = text });
        Assert.Equal(2, t.Roots);                          // A と B（属性・注釈・別の属性を挟んでも）
        Assert.DoesNotContain(t.Reached, u => u.Name == "T.Helper");
    }
}
