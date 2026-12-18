using TraceLoop.Cli;

namespace TraceLoop.Tests;

/// <summary>シナリオ（spec 08 §8.2）。<c>tests/scenarios/*.scn</c> を全部流し、各ステップの期待と、全シナリオ共通の自動検査（検査の違反・ログの漏れ）を確かめる。</summary>
public class ScenarioTests
{
    public static IEnumerable<object[]> Scenarios() =>
        Directory.EnumerateFiles(Path.Combine(TestSupport.RepoRoot(), "tests", "scenarios"), "*.scn").Order(StringComparer.Ordinal)
            .Select(f => new object[] { Path.GetFileName(f) });

    static string Report(ScenarioResult r) => string.Join("\n", r.Steps.Where(s => !s.Ok).Select(s => $"  {Path.GetFileName(r.File)}:{s.Line}  {s.Text}\n    → {s.Detail}"));

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Scenario_passes(string name)
    {
        var r = await ScenarioRunner.RunAsync(Path.Combine(TestSupport.RepoRoot(), "tests", "scenarios", name));
        Assert.True(r.Passed, "失敗したステップ:\n" + Report(r));
        // 末尾の自動検査（漏れ検査）が実際に走っている。目印（記録の中身）が 1 件以上あること
        Assert.Contains(r.Steps, s => s.Text.StartsWith("(自動) ログに記録の中身が出ていない") && s.Ok);
    }

    // ---- 実行系そのものの検査（失敗を失敗として報告できること）----

    static async Task<ScenarioResult> RunText(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"scn-{Guid.NewGuid():N}.scn");
        File.WriteAllText(path, text);
        try { return await ScenarioRunner.RunAsync(path, TestSupport.RepoRoot()); }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task A_wrong_expectation_is_reported_with_its_line_number()
    {
        var r = await RunText("fixture samples/ledger-focuscoach\nexpect yaml.C2611_001.status == 完了\n");
        Assert.False(r.Passed);
        var bad = Assert.Single(r.Steps, s => !s.Ok);
        Assert.Equal(2, bad.Line);
        Assert.Contains("対応中", bad.Detail);
    }

    [Fact]
    public async Task A_command_that_succeeds_fails_a_bang_step_and_a_failing_command_fails_a_plain_step()
    {
        var ok = await RunText("fixture samples/ledger-focuscoach\n!check\n");
        Assert.False(ok.Passed);
        var fail = await RunText("fixture samples/ledger-focuscoach\ncr new \"x\" from=F2611_099\n");
        Assert.False(fail.Passed);
    }

    [Fact]
    public async Task Wrong_error_code_is_caught()
    {
        var r = await RunText("fixture samples/ledger-focuscoach\n!cr new \"x\" from=F2611_099 code=E_CONFLICT\n");
        Assert.False(r.Passed);
        Assert.Contains("E_CONFLICT", r.Steps.Last(s => !s.Ok).Detail);
    }

    [Fact]
    public async Task Violations_at_the_end_fail_the_scenario_unless_allowed()
    {
        var fx = "fixture tests/scenarios/fixtures/broken-ref\n";
        var strict = await RunText(fx);
        Assert.False(strict.Passed);
        Assert.Contains(strict.Steps, s => s.Text.Contains("check.violations") && !s.Ok);
        Assert.True((await RunText("allow-violations\n" + fx)).Passed);
    }

    [Fact]
    public async Task Unknown_path_unknown_fixture_and_commands_before_fixture_are_errors()
    {
        Assert.False((await RunText("fixture samples/ledger-focuscoach\nexpect nothing.here == 1\n")).Passed);
        Assert.False((await RunText("fixture samples/does-not-exist\n")).Passed);
        Assert.False((await RunText("check\n")).Passed);
        Assert.False((await RunText("fixture samples/ledger-focuscoach\ninject nothing=1\n")).Passed);   // 未知の注入は黙って通さない
        Assert.False((await RunText("fixture samples/ledger-focuscoach\nexpect sqlite.entities.count == 1\n")).Passed);   // 索引がまだ無い
    }

    [Fact]
    public async Task Clock_fixes_the_id_month_and_the_history_time()
    {
        var r = await RunText("fixture samples/ledger-focuscoach\nclock 2026-12-01T09:00:00+09:00\nas alice\ncr new \"x\"\n"
            + "expect yaml.C2612_001.created.at == 2026-12-01T09:00:00+09:00\nexpect yaml.C2612_001.created.by == alice\nexpect yaml.seq.counters.C.2612 == 1\nexpect yaml.seq.counters.C.2611 == 1\n");
        Assert.True(r.Passed, Report(r));
    }

    [Fact]
    public async Task The_scenario_command_runs_through_the_cli_and_returns_the_verdict()
    {
        var o = new StringWriter(); var e = new StringWriter();
        var ok = await TraceApp.RunAsync(["scenario", "run", Path.Combine(TestSupport.RepoRoot(), "tests", "scenarios", "cr-new-basic.scn")], o, e, k => k == "TRACELOOP_LOG" ? "off" : null, TestSupport.RepoRoot());
        Assert.Equal(TraceApp.Ok, ok);
        Assert.Contains("シナリオ合格", o.ToString());
        var missing = await TraceApp.RunAsync(["scenario", "run", "nope.scn"], new StringWriter(), e, k => k == "TRACELOOP_LOG" ? "off" : null, TestSupport.RepoRoot());
        Assert.Equal(TraceApp.Usage, missing);
    }
}
