using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>
/// FN-14（spec 04 §4.9、0.66A）: 動作確認の充分性の照合。架空の小さな題材（受付の画面 Ui と、minimal API のサーバー Srv）で、
/// 名前の文字列の結び付き・HTTP の経路でプロセスをまたぐ辺・流すシナリオ・指摘（シナリオなし・通っていない・古い・実行するシナリオなし）を確かめる。
/// StateScope のサンプルでの物差し（仕込みのバグ 15 個）は scripts/verify-regression.py。
/// </summary>
public class VerifyEngineTests
{
    static AnalysisSymbol Fn(string sym, string file, int from, int to) => new(sym, "関数", "p", file, null, "v1:0", null, null, [from, to]);

    static readonly string[] UiSource =
    [
        "namespace Ui;",                                         // 1
        "class MainWindow {",                                    // 2
        "  public MainWindow() {",                               // 3
        "    _go = Btn(\"登録\", \"btnGo\", () => OnGo());",     // 4  ボタンを作って処理を登録する（登録の行の呼び出しは実行でない）
        "    _done = new Label { Name = \"lblDone\" };",         // 5
        "  }",                                                   // 6
        "  void OnGo() {",                                       // 7
        "    Post(\"/api/register\");",                          // 8  HTTP の経路の文字列 → サーバーの MapPost
        "    _done.Text = \"ok\";",                              // 9
        "  }",                                                   // 10
        "  void Unused() { }",                                   // 11
        "}",                                                     // 12
    ];

    static readonly string[] SrvSource =
    [
        "var app = Build();",                                    // 1
        "app.MapPost(\"/api/register\", () => Register());",     // 2
        "app.MapGet(\"/api/items\", () => List());",             // 3
        "app.Run();",                                            // 4
        "static class Store {",                                  // 5
        "  public static void Register() { Log(\"registered\"); }", // 6
        "  public static void List() { }",                       // 7
        "}",                                                     // 8
    ];

    static AnalysisGraph Graph() => new(
        [
            Fn("M:Ui.MainWindow.#ctor", "Ui/MainWindow.cs", 3, 6),
            Fn("M:Ui.MainWindow.OnGo", "Ui/MainWindow.cs", 7, 10),
            Fn("M:Ui.MainWindow.Unused", "Ui/MainWindow.cs", 11, 11),
            new AnalysisSymbol("M:Program.<Main>$(System.String[])", "関数", "p", "Srv/Program.cs", null, "v1:0", null, null, null),
            Fn("M:Store.Register", "Srv/Program.cs", 6, 6),
            Fn("M:Store.List", "Srv/Program.cs", 7, 7),
        ],
        [new AnalysisEntry("M:Ui.MainWindow.#ctor", "コンストラクタ", "確実", null)], [], [], []);

    static VerifySource Source() => new(
        new Dictionary<string, string[]> { ["Ui/MainWindow.cs"] = UiSource, ["Srv/Program.cs"] = SrvSource },
        new Dictionary<string, string> { ["Ui/Ui.csproj"] = "<Project><PropertyGroup><AssemblyName>Fict.Ui</AssemblyName></PropertyGroup></Project>", ["Srv/Srv.csproj"] = "<Project/>" });

    static JsonNode Index() => JsonNode.Parse("""
        {
          "format": "statescope-index/1",
          "terminals": [
            { "name": "server", "adapter": "log", "launch": { "file": "Srv.exe" }, "elements": [], "states": [], "forbidden": [],
              "events": [ { "name": "registered", "log": { "pattern": "^registered" } } ], "dialogs": [] },
            { "name": "ui", "adapter": "uia", "launch": { "file": "Fict.Ui.exe" },
              "elements": [ { "key": "btnGo", "implicit": true }, { "key": "lblDone", "implicit": true } ],
              "states": [ { "name": "Ready", "elements": ["btnGo"], "actions": [ { "name": "go", "ops": [ { "kind": "click", "element": "btnGo" } ] } ] }, { "name": "Done", "elements": ["lblDone"] } ],
              "forbidden": [ { "name": "crash", "process": "crashed" } ], "events": [], "dialogs": [] }
          ],
          "constraints": [ { "name": "registered shows", "when": { "terminal": "server", "event": "registered" }, "then": { "terminal": "ui", "reaches": "Done" }, "refs": ["ui"] } ],
          "agreements": [],
          "scenarios": [
            { "id": "register", "launch": ["server", "ui"], "steps": [
                { "path": "1", "on": "ui", "reach": { "terminal": "ui", "state": "Ready" } },
                { "path": "2", "on": "ui", "ops": [ { "kind": "click", "element": "btnGo" } ], "reach": { "terminal": "ui", "state": "Done" } } ] },
            { "id": "server-only", "launch": ["server"], "steps": [] },
            { "id": "explore", "skip": true, "launch": ["server", "ui"], "explore": { "terminals": ["ui"] }, "steps": [] }
          ]
        }
        """)!;

    static VerifyModel Model() => VerifyEngine.Build(Index(), Graph(), Source());

    [Fact]
    public void Links_names_routes_and_points()
    {
        var m = Model();
        Assert.Contains(m.Units, u => u.Id == "Srv/Program.cs|Main:MapPost /api/register");
        Assert.Contains(m.Units, u => u.Id == "Srv/Program.cs|Main:startup");
        var go = m.ElementLinks[("ui", "btnGo")];
        Assert.Equal("名前の文字列（確実）", go[m.Units.Single(u => u.Name == "MainWindow.#ctor")]);
        Assert.Contains(go.Keys, u => u.Name == "MainWindow.OnGo");                 // 同じ行で呼ぶ処理（登録の lambda）
        Assert.Contains(m.ElementLinks[("ui", "lblDone")].Keys, u => u.Name == "MainWindow.OnGo");   // 欄 _done を使う
        // HTTP の経路でプロセスをまたぐ辺、サーバーの経路の部品からストアへ
        var onGo = m.Units.Single(u => u.Name == "MainWindow.OnGo");
        var post = m.Units.Single(u => u.Name == "Main:MapPost /api/register");
        Assert.Contains(post, m.Edges[onGo]);
        Assert.Contains(m.Units.Single(u => u.Name == "Store.Register"), m.Edges[post]);
        Assert.Equal("HTTP POST /api/register", m.EdgeWhy[(onGo, post)]);
        // 登録の行（Btn(…, () => OnGo())）の呼び出しは、コンストラクタからの辺にしない
        Assert.DoesNotContain(onGo, m.Edges.GetValueOrDefault(m.Units.Single(u => u.Name == "MainWindow.#ctor")) ?? []);
        Assert.Equal(1, m.Stats.EventsLinked);                                            // ログの文 'registered'（推定）
        Assert.Equal(["HTTP POST /api/register"], m.Stats.CrossKinds);
    }

    [Fact]
    public void A_server_change_runs_the_scenario_that_drives_it_and_not_the_others()
    {
        var m = Model();
        var r = VerifyEngine.Assess(m, new VerifyChange("c1", "", ["Srv/Program.cs|Store.Register"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["register"], r.Plan);                 // 画面の操作 → HTTP → Register を通り、制約（出来事 registered）を見る
        Assert.Equal(["server-only"], r.Excess);
        Assert.Contains("event:server.registered", r.AffectedPoints);
        Assert.Contains("constraint:registered shows", r.AffectedPoints);
        Assert.Contains(r.Findings, f => f.Kind == "実行の記録なし" && f.Scenario == "register");
    }

    [Fact]
    public void Run_records_give_failing_and_stale_and_unvisited_findings()
    {
        var m = Model();
        var runs = VerifyEngine.ReadRuns([("20261210-100000", """
            { "scenarios": [ { "id": "register", "verdict": "fail", "start": "2026-12-10T10:00:00+09:00", "constraintTriggers": { "registered shows": 0 } } ] }
            """, """
            { "terminals": {}, "scenarios": { "register": { "states": { "ui.Ready": 1 }, "constraints": {}, "events": {} } } }
            """)]);
        var r = VerifyEngine.Assess(m, new VerifyChange("c1", "", [], ["Ui/MainWindow.cs:9"], At: "2026-12-12"), runs);
        Assert.Equal(["MainWindow.OnGo"], r.Units.Select(u => u[(u.IndexOf('|') + 1)..]));   // 行 → 部品
        Assert.Equal(["register"], r.Plan);
        Assert.Contains(r.Findings, f => f.Kind == "古い" && f.Scenario == "register");
        Assert.Contains(r.Findings, f => f.Kind == "通っていない" && f.Detail.Contains("fail"));
        Assert.Contains(r.Findings, f => f.Kind == "通っていない（確認点）" && f.Detail.Contains("state:ui.Done"));
    }

    [Fact]
    public void Unreached_code_has_no_scenario_and_the_output_is_deterministic()
    {
        var m = Model();
        var r = VerifyEngine.Assess(m, new VerifyChange("c1", "", ["Ui/MainWindow.cs|MainWindow.Unused"]), new Dictionary<string, RunSummary>());
        Assert.Empty(r.Plan);
        Assert.Contains(r.Findings, f => f.Kind == "確認点なし");
        Assert.Contains(r.Findings, f => f.Kind == "実行するシナリオなし");
        var a = VerifyEngine.Assess(Model(), new VerifyChange("c", "", ["Srv/Program.cs|Store.Register"]), new Dictionary<string, RunSummary>());
        var b = VerifyEngine.Assess(Model(), new VerifyChange("c", "", ["Srv/Program.cs|Store.Register"]), new Dictionary<string, RunSummary>());
        Assert.Equal(a.AffectedPoints, b.AffectedPoints);
        Assert.Equal(a.Findings, b.Findings);
    }

    [Fact]
    public void Skipped_scenarios_are_offered_for_a_manual_run_not_planned()
    {
        // 0.67A（改善のサイクル）: 定義で skip のシナリオ（探索）は通常の実行で流れないので、流すシナリオに入れない
        var m = Model();
        Assert.True(m.Scenarios["explore"].Skip);
        var r = VerifyEngine.Assess(m, new VerifyChange("c1", "", ["Srv/Program.cs|Store.Register"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["register"], r.Plan);
        Assert.Equal(["explore"], r.ManualOnly);
        Assert.DoesNotContain("explore", r.Excess);
    }

    static Stamp At(string day) => new("tester", day + "T10:00:00+09:00");

    static ChangeRequest Cr() => new()
    {
        Id = "C2611_009", Title = "登録を直す", Status = CrStatus.InProgress,
        Screening =
        [
            new Screening { Target = new ScreeningTarget(null, null, new Anchor { Root = "app", File = "Srv/Program.cs", Kind = AnchorKind.Function, Symbol = "M:Store.Register" }, null), Decision = Decision.Target, Decided = At("2026-11-05") },
            new Screening { Target = new ScreeningTarget(null, null, new Anchor { Root = "app", File = "Srv/Program.cs", Kind = AnchorKind.Function, Symbol = "M:Store.List" }, null), Decision = Decision.Excluded, Decided = At("2026-11-06") },
            new Screening { Target = new ScreeningTarget(null, null, new Anchor { Root = "other", File = "x.cs", Kind = AnchorKind.Function, Symbol = "M:X.Y" }, null), Decision = Decision.Target, Decided = At("2026-11-07") },
        ],
        Items = [new DevItem { Id = "C2611_009-01", Kind = ItemKind.Impact, Summary = "StateScope のシナリオ register を流して確かめる（動作確認の充分性）", Status = ItemStatus.NotStarted }],
    };

    [Fact]
    public void A_change_request_becomes_a_change_of_its_target_functions_and_gaps_become_items_once()
    {
        var ch = VerifyCr.ChangeFrom(Cr(), "app");
        Assert.Equal(["Srv/Program.cs|Store.Register"], ch.Units);   // 対象だけ・この root だけ（対象外・別の root は入れない）
        Assert.Equal("2026-11-07", VerifyCr.ChangeFrom(Cr()).At);    // 最後に「対象」にした日（古いの判定に使う）
        var a = VerifyEngine.Assess(Model(), ch, new Dictionary<string, RunSummary>());
        var p = VerifyCr.ItemsFor(a, Cr().Items);
        // register の「実行の記録なし」は、同じ要約のアイテムがすでにあるので足さない
        Assert.DoesNotContain(p, x => x.Summary.Contains("register", StringComparison.Ordinal));
        var unreached = VerifyEngine.Assess(Model(), new VerifyChange("c", "", ["Ui/MainWindow.cs|MainWindow.Unused"]), new Dictionary<string, RunSummary>());
        var p2 = VerifyCr.ItemsFor(unreached, []);
        Assert.Equal([ItemKind.AddTest], p2.Select(x => x.Kind));
        Assert.Contains("実行する StateScope のシナリオを足す", p2[0].Summary);
    }

    [Fact]
    public void Local_yml_keeps_the_statescope_places()
    {
        var d = new List<Diag>();
        var l = LedgerCodec.ReadLocalConfig(YamlCodec.Parse("""
            user:
              name: "tester"
            verify:
              statescope:
                index: "C:/work/index.json"
                runs: "C:/work/runs"
                root: "app"
            """), "local.yml", d);
        Assert.Empty(d);
        Assert.Equal(new VerifyStateScope("C:/work/index.json", "C:/work/runs", "app"), l!.StateScope);
        var back = LedgerCodec.ReadLocalConfig(YamlCodec.Parse(YamlCodec.Write(LedgerCodec.Write(l))), "local.yml", d);
        Assert.Equal(l.StateScope, back!.StateScope);
        Assert.Null(LedgerCodec.ReadLocalConfig(YamlCodec.Parse("verify:\n  statescope:\n    other: 1\n"), "local.yml", d));   // 知らないキーは誤り
    }

    // ---- 0.68A（改善のサイクル、StateScope 自身のソースで見つけた外れ）: XAML・src/<プロジェクト>/・URL の経路・static Main ----

    static readonly string[] Xaml =
    [
        "<Window x:Class=\"App.MainWindow\">",                                          // 1
        "  <StackPanel>",                                                                  // 2
        "    <Button x:Name=\"RunButton\" Content=\"Run\"",                             // 3  属性が 2 行にまたがる
        "            Click=\"OnRun\"/>",                                                  // 4
        "    <ItemsControl x:Name=\"Rows\">",                                            // 5
        "      <ItemsControl.ItemTemplate><DataTemplate>",                                 // 6
        "          <TextBlock x:Name=\"RowId\" Text=\"{Binding Id}\"/>",                // 7  テンプレートの中（欄にならない）
        "          <CheckBox AutomationProperties.AutomationId=\"{Binding Id, StringFormat=pick_{0}}\"/>",   // 8 書式の AutomationId
        "      </DataTemplate></ItemsControl.ItemTemplate>",                               // 9
        "    </ItemsControl>",                                                             // 10
        "  </StackPanel>",                                                                 // 11
        "</Window>",                                                                       // 12
    ];
    static readonly string[] XamlCs =
    [
        "namespace App;",                                             // 1
        "partial class MainWindow {",                                 // 2
        "  void OnRun(object s, RoutedEventArgs e) { Client.Connect(); }",   // 3
        "  void Refresh() { Rows.ItemsSource = null; }",              // 4
        "}",                                                          // 5
    ];
    static readonly string[] ClientCs = ["namespace App;", "static class Client {", "  public static void Connect() { Open($\"ws://{Address}/ws\"); }", "}"];
    static readonly string[] AgentProgram = ["namespace Agent;", "static class Program {", "  static int Main(string[] a) { Server.Start(); return 0; }", "}"];
    static readonly string[] AgentServer =
    [
        "namespace Agent;",                                            // 1
        "class Server {",                                              // 2
        "  public static void Start() { _web.Map(\"/ws\", Handle); }", // 3  受け口の登録（処理は接続で動く）
        "  static void Handle() { AgentLog.Info($\"host connected from {x}\"); }",   // 4
        "}",                                                           // 5
    ];

    static VerifyModel NestedModel()
    {
        var graph = new AnalysisGraph(
            [
                Fn("M:App.MainWindow.OnRun", "src/App/MainWindow.xaml.cs", 3, 3),
                Fn("M:App.MainWindow.Refresh", "src/App/MainWindow.xaml.cs", 4, 4),
                Fn("M:App.Client.Connect", "src/App/Client.cs", 3, 3),
                Fn("M:Agent.Program.Main", "src/Agent/Program.cs", 3, 3),
                Fn("M:Agent.Server.Start", "src/Agent/Server.cs", 3, 3),
                Fn("M:Agent.Server.Handle", "src/Agent/Server.cs", 4, 4),
            ],
            [new AnalysisEntry("M:App.MainWindow.OnRun", "XAMLイベント", "確実", "xaml handler"), new AnalysisEntry("M:Agent.Program.Main", "main", "確実", null)],
            [new AnalysisCall("M:App.MainWindow.OnRun", "M:App.Client.Connect", "確実", "call", 1), new AnalysisCall("M:Agent.Program.Main", "M:Agent.Server.Start", "確実", "call", 1)], [], []);
        var src = new VerifySource(
            new Dictionary<string, string[]>
            {
                ["src/App/MainWindow.xaml"] = Xaml, ["src/App/MainWindow.xaml.cs"] = XamlCs, ["src/App/Client.cs"] = ClientCs,
                ["src/Agent/Program.cs"] = AgentProgram, ["src/Agent/Server.cs"] = AgentServer,
            },
            new Dictionary<string, string> { ["src/App/App.csproj"] = "<Project/>", ["src/Agent/Agent.csproj"] = "<Project/>" });
        var index = JsonNode.Parse("""
            {
              "format": "statescope-index/1",
              "terminals": [
                { "name": "agent", "adapter": "log", "launch": { "file": "Agent.exe" }, "elements": [], "states": [], "forbidden": [],
                  "events": [ { "name": "hostConnected", "log": { "pattern": "^host connected" } } ], "dialogs": [] },
                { "name": "desktop", "adapter": "uia", "launch": { "file": "App.exe" },
                  "elements": [ { "key": "RunButton", "implicit": true }, { "key": "rowIds", "id": "RowId", "all": true }, { "key": "pickA", "id": "pick_a" } ],
                  "states": [ { "name": "Done", "elements": ["rowIds", "pickA"] } ], "forbidden": [], "events": [], "dialogs": [] }
              ],
              "constraints": [ { "name": "connects", "when": { "terminal": "agent", "event": "hostConnected" }, "then": { "terminal": "desktop", "reaches": "Done" }, "refs": ["desktop"] } ],
              "agreements": [],
              "scenarios": [
                { "id": "run", "launch": ["agent", "desktop"], "steps": [ { "path": "1", "on": "desktop", "ops": [ { "kind": "click", "element": "RunButton" } ], "reach": { "terminal": "desktop", "state": "Done" } } ] },
                { "id": "idle", "launch": ["agent", "desktop"], "steps": [] }
              ]
            }
            """)!;
        return VerifyEngine.Build(index, graph, src);
    }

    [Fact]
    public void Xaml_names_nested_projects_url_routes_and_static_main_are_linked()
    {
        var m = NestedModel();
        Assert.Equal(3, m.Stats.ElementsLinked);
        Assert.Equal("XAML のイベント Click（確実）", m.ElementLinks[("desktop", "RunButton")][m.Units.Single(u => u.Name == "MainWindow.OnRun")]);
        Assert.Equal("入れ物 Rows を使う（推定）", m.ElementLinks[("desktop", "rowIds")][m.Units.Single(u => u.Name == "MainWindow.Refresh")]);   // テンプレートの中
        Assert.Contains(m.ElementLinks[("desktop", "pickA")].Keys, u => u.Name == "MainWindow.Refresh");                                         // 書式の AutomationId
        Assert.Equal("src/App", m.Units.Single(u => u.Name == "MainWindow.OnRun").Dir);                                                          // src/<プロジェクト>/
        var connect = m.Units.Single(u => u.Name == "Client.Connect");
        var handle = m.Units.Single(u => u.Name == "Server.Handle");
        Assert.Equal("URL /ws", m.EdgeWhy[(connect, handle)]);                                                                                   // ws://…/ws → .Map("/ws", Handle)
        Assert.Contains(m.Entries["agent"], u => u.Name == "Program.Main");                                                                       // static Main はログの端末の入口
        Assert.DoesNotContain(m.Entries["desktop"], u => u.Name == "MainWindow.OnRun");                                                          // XAML のイベントの処理は入口でない
        Assert.Equal(1, m.Stats.EventsLinked);                                                                                                   // AgentLog.Info($"host connected …")
    }

    [Fact]
    public void A_change_behind_a_websocket_runs_only_the_scenario_that_connects()
    {
        var m = NestedModel();
        var r = VerifyEngine.Assess(m, new VerifyChange("c", "", ["src/Agent/Server.cs|Server.Handle"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["run"], r.Plan);       // ボタン → 接続 → 受け口の処理 → 出来事 → 制約
        Assert.Equal(["idle"], r.Excess);    // 起動するだけでは受け口の処理は動かない（XAML の処理は入口でない）
    }

    // ---- 0.69A（改善のサイクル 2 回目、StateScope の履歴の回帰）: 欄の初期化子・道具モード・機能での絞り込み ----

    static readonly string[] ToolProbe =
    [
        "static class Probe {",                                                   // 1
        "  public static readonly bool Enabled = ReadEnabled();",                 // 2  欄の初期化子（処理の外）
        "  static bool ReadEnabled() { return true; }",                           // 3
        "  public static void Report() { if (Enabled) Send(); }",                 // 4  欄を読む
        "  static void Send() { }",                                               // 5
        "}",                                                                      // 6
    ];
    static readonly string[] ToolRunner =
    [
        "class Runner {",                                                         // 1
        "  void WaitReach(Reach r) {",                                            // 2
        "    var g = r.GiveUpAfter;",                                             // 3  早めにあきらめる（機能 giveUpAfter）
        "    Check(r);",                                                          // 4
        "  }",                                                                    // 5
        "  void Check(Reach r) { }",                                              // 6
        "}",                                                                      // 7
    ];
    static readonly string[] ToolUia = ["class UiaAdapter {", "  void Act() { }", "}"];
    static readonly string[] SutApp = ["class Shop {", "  void OnBuy() { Probe.Report(); }", "}"];

    static VerifyModel ToolModel(bool harness)
    {
        var graph = new AnalysisGraph(
            [
                Fn("M:Probe.ReadEnabled", "tool/Probe/Probe.cs", 3, 3), Fn("M:Probe.Report", "tool/Probe/Probe.cs", 4, 4), Fn("M:Probe.Send", "tool/Probe/Probe.cs", 5, 5),
                Fn("M:Runner.WaitReach", "tool/Host/Runner.cs", 2, 5), Fn("M:Runner.Check", "tool/Host/Runner.cs", 6, 6),
                Fn("M:UiaAdapter.Act", "tool/Agent/UiaAdapter.cs", 2, 2),
                Fn("M:Shop.OnBuy", "app/Shop/Shop.cs", 2, 2),
            ],
            [],
            [new AnalysisCall("M:Shop.OnBuy", "M:Probe.Report", "確実", "call", 1), new AnalysisCall("M:Runner.WaitReach", "M:Runner.Check", "確実", "call", 1)],
            [new AnalysisData("M:Probe.Report", "F:Probe.Enabled", "read", "確実", 1)], []);
        var src = new VerifySource(
            new Dictionary<string, string[]> { ["tool/Probe/Probe.cs"] = ToolProbe, ["tool/Host/Runner.cs"] = ToolRunner, ["tool/Agent/UiaAdapter.cs"] = ToolUia, ["app/Shop/Shop.cs"] = SutApp },
            new Dictionary<string, string> { ["tool/Probe/Probe.csproj"] = "<Project/>", ["tool/Host/Host.csproj"] = "<Project/>", ["tool/Agent/Agent.csproj"] = "<Project/>", ["app/Shop/Shop.csproj"] = "<Project/>" });
        var index = JsonNode.Parse("""
            {
              "format": "statescope-index/1",
              "terminals": [
                { "name": "shop", "adapter": "uia", "launch": { "file": "Shop.exe" }, "elements": [ { "key": "btnBuy", "implicit": true } ],
                  "states": [ { "name": "Bought", "elements": ["btnBuy"] } ], "forbidden": [], "events": [], "dialogs": [] },
                { "name": "api", "adapter": "http", "elements": [], "states": [ { "name": "Up", "elements": [] } ], "forbidden": [], "events": [], "dialogs": [] }
              ],
              "constraints": [], "agreements": [],
              "scenarios": [
                { "id": "buy", "launch": ["shop"], "steps": [ { "path": "1", "on": "shop", "ops": [ { "kind": "click", "element": "btnBuy" } ], "reach": { "terminal": "shop", "state": "Bought" } } ] },
                { "id": "slow", "launch": ["shop"], "steps": [ { "path": "1", "on": "shop", "reach": { "terminal": "shop", "state": "Bought", "giveUpAfter": "5s" } } ] },
                { "id": "api-only", "launch": ["api"], "steps": [ { "path": "1", "on": "api", "reach": { "terminal": "api", "state": "Up" } } ] }
              ]
            }
            """)!;
        var shopSrc = new VerifySource(src.Files.ToDictionary(p => p.Key, p => p.Key == "app/Shop/Shop.cs" ? new[] { "class Shop {", "  void OnBuy() { Probe.Report(); _b = \"btnBuy\"; }", "}" } : p.Value), src.CsprojTexts);
        return VerifyEngine.Build(index, graph, shopSrc, harness ? ["tool/Host", "tool/Agent"] : null);
    }

    [Fact]
    public void A_field_initializer_links_the_reader_to_the_method_it_calls()
    {
        var m = ToolModel(harness: false);
        var report = m.Units.Single(u => u.Name == "Probe.Report");
        var read = m.Units.Single(u => u.Name == "Probe.ReadEnabled");
        Assert.Equal("欄の初期化子 Enabled", m.EdgeWhy[(report, read)]);
        var r = VerifyEngine.Assess(m, new VerifyChange("c", "", ["tool/Probe/Probe.cs|Probe.ReadEnabled"]), new Dictionary<string, RunSummary>());
        Assert.Contains("buy", r.Plan);   // 画面の操作 → 申告 → 欄 → 有効の判定
    }

    [Fact]
    public void Tool_code_runs_in_every_scenario_adapter_code_only_with_its_adapter_and_lines_narrow_by_feature()
    {
        var plain = VerifyEngine.Assess(ToolModel(harness: false), new VerifyChange("c", "", ["tool/Host/Runner.cs|Runner.Check"]), new Dictionary<string, RunSummary>());
        Assert.Empty(plain.Plan);                                         // 道具モードでなければ、サンプルのシナリオは道具を動かさない
        var m = ToolModel(harness: true);
        Assert.Null(m.Harness[m.Units.Single(u => u.Name == "Runner.Check")]);
        Assert.Equal("uia", m.Harness[m.Units.Single(u => u.Name == "UiaAdapter.Act")]);
        var all = VerifyEngine.Assess(m, new VerifyChange("c", "", ["tool/Host/Runner.cs|Runner.Check"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["api-only", "buy", "slow"], all.Plan);              // 実行の仕組みはどのシナリオでも動く
        var uia = VerifyEngine.Assess(m, new VerifyChange("c", "", ["tool/Agent/UiaAdapter.cs|UiaAdapter.Act"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["buy", "slow"], uia.Plan);                          // UIA の端末を起動するシナリオだけ
        var line = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3"]), new Dictionary<string, RunSummary>());
        Assert.Equal(["slow"], line.Plan);                                // 変えた行が giveUpAfter に触れる → それを使うシナリオだけ
        Assert.Contains("buy", line.Excess);
    }

    [Fact]
    public void A_diff_narrows_per_changed_part_and_counts_the_text_it_removed()
    {
        var m = ToolModel(harness: true);
        var none = new Dictionary<string, RunSummary>();
        // 書き換えで今の行から機能の名前が消えても、消した行（前の姿）が触れていれば絞る
        var replaced = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3"], Removed: [new("tool/Host/Runner.cs:3", "    var g = r.GiveUpAfter;", true)]), none);
        Assert.Equal(["slow"], replaced.Plan);
        // 同じ部品で機能に触れない行も変えたら絞らない（取りこぼしより流し過ぎ）。空行・括弧・注釈は数えない
        var mixed = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3", "tool/Host/Runner.cs:4"]), none);
        Assert.Equal(["api-only", "buy", "slow"], mixed.Plan);
        var neutral = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3", "tool/Host/Runner.cs:5"],
            Removed: [new("tool/Host/Runner.cs:5", "    // old note")]), none);
        Assert.Equal(["slow"], neutral.Plan);
        // 消しただけの行も 1 か所に数える（機能に触れない行を消した → 絞らない）。消しただけでも部品は変えた部品になる
        var deleted = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3"], Removed: [new("tool/Host/Runner.cs:4", "    Log(r);")]), none);
        Assert.Equal(["api-only", "buy", "slow"], deleted.Plan);
        var onlyDeleted = VerifyEngine.Assess(m, new VerifyChange("c", "", [], [], Removed: [new("tool/Host/Runner.cs:6", "    Trace(r);")]), none);
        Assert.Equal(["tool/Host/Runner.cs|Runner.Check"], onlyDeleted.Units);
        // 機能で絞る部品と絞らない部品が混ざれば、シナリオは部品ごとの和
        var two = VerifyEngine.Assess(m, new VerifyChange("c", "", [], ["tool/Host/Runner.cs:3", "tool/Agent/UiaAdapter.cs:2"]), none);
        Assert.Equal(["buy", "slow"], two.Plan);
        // 名前で指した部品は絞らない（どの行を変えたか分からない）
        var named = VerifyEngine.Assess(m, new VerifyChange("c", "", ["tool/Host/Runner.cs|Runner.WaitReach"], ["tool/Host/Runner.cs:3"]), none);
        Assert.Equal(["api-only", "buy", "slow"], named.Plan);
    }

    [Fact]
    public void Local_yml_keeps_the_harness_folders()
    {
        var d = new List<Diag>();
        var l = LedgerCodec.ReadLocalConfig(YamlCodec.Parse("verify:\n  statescope:\n    harness:\n      - \"src/StateScope.Host\"\n      - \"src/StateScope.Agent\"\n"), "local.yml", d);
        Assert.Empty(d);
        Assert.Equal(["src/StateScope.Host", "src/StateScope.Agent"], l!.StateScope!.Harness);
        var back = LedgerCodec.ReadLocalConfig(YamlCodec.Parse(YamlCodec.Write(LedgerCodec.Write(l))), "local.yml", d);
        Assert.Equal(l.StateScope, back!.StateScope);
    }

    [Fact]
    public void Rejects_something_that_is_not_an_index()
    {
        Assert.Throws<FormatException>(() => VerifyEngine.Build(JsonNode.Parse("""{ "format": "x" }""")!, Graph(), Source()));
    }

    static readonly string[] Types =
    [
        "namespace App;",                                   // 1
        "public enum Kind",                                 // 2
        "{",                                                // 3
        "    A,",                                           // 4  列挙型の中: どの部品にも寄せない
        "}",                                                // 5
        "public sealed class Holder",                       // 6
        "{",                                                // 7
        "    readonly int _x = 1;",                         // 8  欄の初期化子 → Holder のコンストラクタ
        "    public Holder() { }",                          // 9
        "    public void M() { }",                          // 10
        "    string S { get; } = \"}\"; // {",              // 11 文字列・コメントの括弧は数えない → Holder
        "    sealed class Inner",                           // 12
        "    {",                                            // 13
        "        int _z = 3;",                              // 14 内側の型 → Inner のコンストラクタ
        "        public Inner() { }",                       // 15
        "    }",                                            // 16
        "    int _after = 2;",                              // 17 内側の型のあと → Holder（後ろにコンストラクタが無いので最後のもの）
        "}",                                                // 18
        "public sealed record Plain(int A);",               // 19 コンストラクタの無い型: 寄せない
        "static class NoCtor {",                            // 20
        "    static readonly int Y = 2;",                   // 21 コンストラクタの無い型: 別の型のコンストラクタに寄せない
        "    public static void F() { }",                   // 22
        "}",                                                // 23
    ];

    [Fact]
    public void A_line_outside_functions_goes_only_to_a_constructor_of_its_own_type()
    {
        // 0.82A [仮案-68]: 0.81A は列挙型に 1 語足した行が、同じファイルの別の型のコンストラクタに付き、全シナリオを選んだ
        const string f = "App/Types.cs";
        var units = new List<VUnit>
        {
            new(f, "Holder.#ctor", 9, 9, "cs"), new(f, "Holder.M", 10, 10, "cs"), new(f, "Inner.#ctor", 15, 15, "cs"), new(f, "NoCtor.F", 22, 22, "cs"),
        };
        var lines = new Dictionary<string, string[]> { [f] = Types };
        string? At(int line) => VerifyEngine.UnitAt(units, lines, f, line)?.Name;
        Assert.Null(At(4));
        Assert.Null(At(1));
        Assert.Equal("Holder.#ctor", At(8));
        Assert.Equal("Holder.M", At(10));
        Assert.Equal("Holder.#ctor", At(11));
        Assert.Equal("Inner.#ctor", At(14));
        Assert.Equal("Holder.#ctor", At(17));
        Assert.Null(At(19));
        Assert.Null(At(21));
        Assert.Equal(("enum", "Kind"), VerifyEngine.EnclosingType(Types, 4));
        Assert.Equal(("class", "Inner"), VerifyEngine.EnclosingType(Types, 14));
        Assert.Equal(("record", "Plain"), VerifyEngine.EnclosingType(Types, 19));
        Assert.Null(VerifyEngine.EnclosingType(Types, 1));
        Assert.True(VerifyEngine.CsHeader("using TraceLoop.Core.Ledger;"));
        Assert.True(VerifyEngine.CsHeader("global using System.Text;"));
        Assert.True(VerifyEngine.CsHeader("namespace App;"));
        Assert.False(VerifyEngine.CsHeader("using (var s = Open()) { }"));
        Assert.False(VerifyEngine.CsHeader("public enum Kind { A }"));
    }
}
