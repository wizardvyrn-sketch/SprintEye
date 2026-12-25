using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>0.89A [仮案-79]: StateScope 1.64A の HTTP の確認と、1.65A の never を照合に読む。架空の小さなサーバー。</summary>
public class VerifyNeverAndHttpCheckTests
{
    static readonly string[] Srv =
    [
        "var app = Build();",                                                          // 1
        "app.MapGet(\"/api/tickets\", () => Store.List());",                           // 2
        "app.MapPost(\"/api/tickets\", () => Store.Register());",                      // 3
        "app.MapPost(\"/api/tickets/{number}/cancel\", (string number) => Store.Cancel(number));",   // 4
        "static class Store {",                                                        // 5
        "  public static void List() { }",                                             // 6
        "  public static void Register() { }",                                         // 7
        "  public static void Cancel(string n) { }",                                   // 8
        "}",                                                                           // 9
    ];

    static VerifyModel Model(string extra, string steps) => VerifyEngine.Build(JsonNode.Parse($$"""
        { "format": "statescope-index/1",
          "terminals": [
            { "name": "srv", "adapter": "log", "launch": { "file": "Srv.exe" }, "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] },
            { "name": "db", "adapter": "http", "http": { "urlPath": "/api/tickets" }, "data": ["waiting.items"], "elements": [], "states": [], "forbidden": [], "events": [], "dialogs": [] } ],
          "constraints": [], "agreements": []{{extra}},
          "scenarios": [ { "id": "s", "launch": ["srv", "db"], "steps": [ {{steps}} ] }, { "id": "only-db", "launch": ["db"], "steps": [] } ] }
        """)!, new AnalysisGraph([.. new[] { ("List", 6), ("Register", 7), ("Cancel", 8) }.Select(x => new AnalysisSymbol($"M:Store.{x.Item1}", "関数", "p", "Srv/Program.cs", null, "v1:0", null, null, [x.Item2, x.Item2])),
            new("M:Program.<Main>$(System.String[])", "関数", "p", "Srv/Program.cs", null, "v1:0", null, null, null)], [], [], [], []),
        new VerifySource(new Dictionary<string, string[]> { ["Srv/Program.cs"] = Srv }, new Dictionary<string, string> { ["Srv/Srv.csproj"] = "<Project/>" }));

    static List<string> Routes(string method, string path) =>
        [.. VerifyEngine.HttpCheckUnits(JsonNode.Parse($$"""{ "method": "{{method}}", "urlPath": "{{path}}" }""")!, Model("", "").Units).Select(u => u.Name)];

    [Fact]
    public void A_check_url_is_matched_to_the_server_route()
    {
        Assert.Equal(["Main:MapPost /api/tickets"], Routes("POST", "/api/tickets"));
        Assert.Equal(["Main:MapGet /api/tickets"], Routes("HEAD", "/API/tickets/"));
        Assert.Equal(["Main:MapPost /api/tickets/{number}/cancel"], Routes("POST", "/api/tickets/A0002/cancel"));
        Assert.Equal(["Main:MapPost /api/tickets/{number}/cancel"], Routes("POST", "/api/tickets/$%7Bnum%7D/cancel"));   // 索引の URL は ${num} が %7B で来る
        Assert.Equal(["Main:MapGet /api/tickets"], Routes("GET", "/api/$%7Bkind%7D"));
        Assert.Empty(Routes("DELETE", "/api/tickets"));
    }

    [Fact]
    public void An_http_check_watches_only_the_route_it_calls()
    {
        var m = Model("", """{ "path": "1", "check": { "http": { "method": "POST", "urlPath": "/api/tickets" } } }""");
        var p = Assert.Single(m.Points, x => x.Key.StartsWith("check:"));
        Assert.Equal("check:s.1:POST /api/tickets", p.Key);
        Assert.Equal(["Main:MapPost /api/tickets"], p.Value.Units.Keys.Select(u => u.Name));
        Assert.Contains(p.Key, m.Scenarios["s"].Observed);
        Assert.Contains(m.Scenarios["s"].Runs, u => u.Name == "Store.Register");   // 確認が呼ぶ入口の先も、シナリオが実行する部品
        // 入口が見つからなければ、スクリプトの確認と同じ（推定）
        m = Model("", """{ "path": "1", "check": { "http": { "method": "GET", "urlPath": "/other" } } }""");
        Assert.Contains("推定", m.Points["check:s.1:GET /other"].Units.Values.First());
    }

    [Fact]
    public void Never_rules_are_points_watched_by_scenarios_that_run_all_their_terminals()
    {
        var m = Model(""", "never": [ { "name": "n", "refs": ["db.waiting", "srv.process"] }, { "name": "off", "off": true, "refs": ["db.waiting"] } ]""", "");
        var p = m.Points["never:n"];
        Assert.Contains(p.Units.Keys, u => u.Name == "Main:MapGet /api/tickets");
        Assert.False(m.Points.ContainsKey("never:off"));
        Assert.Contains("never:n", m.Scenarios["s"].Observed);
        Assert.DoesNotContain("never:n", m.Scenarios["only-db"].Observed);   // srv を起動しない
    }
}
