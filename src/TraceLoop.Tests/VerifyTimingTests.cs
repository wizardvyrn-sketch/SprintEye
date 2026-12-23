using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>
/// 0.87A（spec 04 §4.9 [仮案-75]・[仮案-76]）: 「繰り返して流す・別の環境で流す」の案内と、実行の記録の揺れ。
/// 架空の小さな題材: 待つ C# の関数・購読する関数・数を足すだけの関数、Java の橋渡し（版を見る分岐）、テストの側の待つ関数。
/// </summary>
public class VerifyTimingTests
{
    static AnalysisSymbol Fn(string sym, string file, int from, int to) => new(sym, "関数", "p", file, null, "v1:0", null, null, [from, to]);

    static readonly string[] Session =
    [
        "class Session {",                                                     // 1
        "  async Task Wait() {",                                               // 2
        "    await Task.Delay(TimeSpan.FromMilliseconds(500));",              // 3
        "  }",                                                                 // 4
        "  void Hook() { device.Changed += (s, e) => Seen(); }",              // 5
        "  void Count() { this.total += step; Log(\"Task.Delay\"); } // Thread.Sleep", // 6
        "  void Guard() { try { Go(); } catch (TimeoutException) { } }",      // 7
        "  void Check() { if (OperatingSystem.IsWindows()) Go(); }",          // 8
        "}",                                                                   // 9
    ];

    static readonly string[] Bridge =
    [
        "public class Bridge {",                                               // 1
        "    void clearCache() {",                                             // 2
        "        if (Build.VERSION.SDK_INT >= 34) node.refresh();",            // 3
        "    }",                                                               // 4
        "    void later() {",                                                  // 5
        "        handler.postDelayed(this::run, 100);",                        // 6
        "    }",                                                               // 7
        "}",                                                                   // 8
    ];

    static readonly string[] Tests =
    [
        "class SessionTests {",                                                // 1
        "  [Fact] public async Task Waits() { await Task.Delay(1); }",        // 2
        "}",                                                                   // 3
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
            Fn("M:Session.Wait", "App/Session.cs", 2, 4), Fn("M:Session.Hook", "App/Session.cs", 5, 5), Fn("M:Session.Count", "App/Session.cs", 6, 6),
            Fn("M:Session.Guard", "App/Session.cs", 7, 7), Fn("M:Session.Check", "App/Session.cs", 8, 8),
            Fn("M:SessionTests.Waits", "Tests/SessionTests.cs", 2, 2),
        };
        var files = new Dictionary<string, string[]> { ["App/Session.cs"] = Session, ["android/Bridge.java"] = Bridge, ["Tests/SessionTests.cs"] = Tests };
        var projects = new Dictionary<string, string> { ["App/App.csproj"] = "<Project/>", ["Tests/Tests.csproj"] = "<Project/>" };
        return VerifyEngine.Build(Index(), new AnalysisGraph(syms, [], [], [], []), new VerifySource(files, projects));
    }

    static VUnit U(VerifyModel m, string name) => m.Units.Concat(m.OtherUnits).Single(u => u.Name == name);

    [Fact]
    public void Time_and_environment_marks_skip_strings_comments_sums_and_exception_names()
    {
        var m = Model();
        Assert.Equal(["Task.Delay", "TimeSpan.FromMilliseconds"], VerifyEngine.TimeMarks(U(m, "Session.Wait"), m.Lines));
        Assert.Equal(["Changed +="], VerifyEngine.TimeMarks(U(m, "Session.Hook"), m.Lines));
        Assert.Empty(VerifyEngine.TimeMarks(U(m, "Session.Count"), m.Lines));     // 数の足し算・文字列の中・注釈の中
        Assert.Empty(VerifyEngine.TimeMarks(U(m, "Session.Guard"), m.Lines));     // 例外の名前だけでは時間に依らない
        Assert.Equal(["OperatingSystem.IsWindows"], VerifyEngine.EnvMarks(U(m, "Session.Check"), m.Lines));
        Assert.Empty(VerifyEngine.EnvMarks(U(m, "Session.Wait"), m.Lines));
        Assert.Equal(["端末の中で動く", "Build.VERSION.SDK_INT"], VerifyEngine.EnvMarks(U(m, "Bridge.clearCache"), m.Lines));
        Assert.Equal(["postDelayed"], VerifyEngine.TimeMarks(U(m, "Bridge.later"), m.Lines));
    }

    static Dictionary<string, RunSummary> Runs(params (string Run, string Verdict, string Start)[] rs) =>
        VerifyEngine.ReadRuns(rs.Select(r => (r.Run, $$"""{ "scenarios": [ { "id": "s", "verdict": "{{r.Verdict}}", "start": "{{r.Start}}" } ] }""", (string?)null)));

    [Fact]
    public void Findings_advise_repeats_with_the_run_count_and_environments()
    {
        var m = Model();
        var f = VerifyEngine.TimingFindings(m, [U(m, "Session.Wait"), U(m, "Session.Count"), U(m, "Bridge.clearCache"), U(m, "SessionTests.Waits")], ["s"],
            Runs(("r1", "pass", "2026-11-01T10:00"), ("r2", "pass", "2026-11-09T10:00")), "2026-11-08").ToList();
        var t = Assert.Single(f, x => x.Kind == VerifyEngine.TimingKind);
        Assert.Equal("Session.Wait", t.Point);                                     // テストの側・印の無い部品は挙げない
        Assert.Contains($"を {VerifyEngine.RepeatRuns} 回ほど繰り返して", t.Detail);
        Assert.Contains("記録（変更の日から）: s 1 回", t.Detail);
        var e = Assert.Single(f, x => x.Kind == VerifyEngine.EnvironmentKind);
        Assert.Equal("Bridge.clearCache", e.Point);
        Assert.Contains("人が決める", e.Detail);

        // 実行の記録を読んでいなければ回数は書かない。流すシナリオが無ければそう言う。印が無ければ静か
        Assert.DoesNotContain("記録", VerifyEngine.TimingFindings(m, [U(m, "Session.Wait")], ["s"], new Dictionary<string, RunSummary>(), null).Single().Detail);
        Assert.Contains("繰り返して流すシナリオが無い", VerifyEngine.TimingFindings(m, [U(m, "Session.Wait")], [], new Dictionary<string, RunSummary>(), null).Single().Detail);
        Assert.Empty(VerifyEngine.TimingFindings(m, [U(m, "Session.Count"), U(m, "Session.Guard")], ["s"], new Dictionary<string, RunSummary>(), null));
    }

    [Fact]
    public void Mixed_verdicts_since_the_change_are_flaky()
    {
        var runs = Runs(("r1", "review", "2026-11-01T10:00"), ("r2", "pass", "2026-11-09T10:00"), ("r3", "review", "2026-11-09T11:00"), ("r4", "pass", "2026-11-09T12:00"));
        Assert.Equal("pass", runs["s"].Verdict);                                   // 最後の実行（これまでどおり）
        Assert.Equal(4, runs["s"].History!.Count);
        var f = VerifyEngine.FlakyFinding(runs, "s", null)!;
        Assert.Contains("記録 4 回: pass 2・review 2", f.Detail);
        Assert.Contains("記録 3 回（変更の日から）: pass 2・review 1", VerifyEngine.FlakyFinding(runs, "s", "2026-11-09")!.Detail);
        Assert.Null(VerifyEngine.FlakyFinding(runs, "s", "2026-11-09T12"));      // 1 回だけ
        Assert.Null(VerifyEngine.FlakyFinding(Runs(("r1", "pass", "2026-11-09"), ("r2", "pass", "2026-11-10")), "s", null));   // 判定が同じ
        Assert.Null(VerifyEngine.FlakyFinding(runs, "other", null));              // 記録が無い
    }

    [Fact]
    public void Assess_reports_timing_environment_and_flaky_findings()
    {
        var m = Model();
        var runs = Runs(("r1", "review", "2026-11-09T10:00"), ("r2", "pass", "2026-11-09T11:00"));
        var a = VerifyEngine.Assess(m, new VerifyChange("k", "t", ["App/Session.cs|Session.Wait"], ["android/Bridge.java:3"], "2026-11-08"), runs);
        Assert.Contains(a.Findings, x => x.Kind == VerifyEngine.TimingKind && x.Point == "Session.Wait");
        Assert.Contains(a.Findings, x => x.Kind == VerifyEngine.EnvironmentKind && x.Point == "Bridge.clearCache");
        // 揺れの配線（流すシナリオがある題材）は VerifyDiffTests.Flaky_runs_and_timing_are_shown_by_the_cli
        Assert.DoesNotContain(VerifyCr.ItemsFor(a, []), p => p.Reason is VerifyEngine.TimingKind or VerifyEngine.EnvironmentKind or VerifyEngine.FlakyKind);   // 案内は開発アイテムにしない
    }
}
