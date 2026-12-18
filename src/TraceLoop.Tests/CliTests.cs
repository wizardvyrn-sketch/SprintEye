using TraceLoop.Cli;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

public class CliTests
{
    static async Task<(int Code, string Out, string Err)> Run(string cwd, Func<string, string?>? env, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var inner = env ?? (_ => null);
        var code = await TraceApp.RunAsync(args, o, e, k => k == "TRACELOOP_LOG" ? "off" : inner(k), cwd);   // テストが実環境のログを汚さない
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Check_on_the_sample_ledger_passes()
    {
        var (code, o, e) = await Run(Directory.GetCurrentDirectory(), null, "check", "--ledger", TestSupport.SampleLedger);
        Assert.Equal(TraceApp.Ok, code);
        Assert.Empty(e);
        Assert.Contains("検査: エラー 0・警告 0・情報 3", o);
        Assert.Contains("機能 2・検査事項 2・変更要求 1・協議事項 2", o);
    }

    [Fact]
    public async Task Check_min_hides_lighter_findings()
    {
        var (code, o, _) = await Run(Directory.GetCurrentDirectory(), null, "check", "--ledger", TestSupport.SampleLedger, "--min", "warning");
        Assert.Equal(TraceApp.Ok, code);
        Assert.DoesNotContain("I_BLOCKED", o);
        var (code2, _, e2) = await Run(Directory.GetCurrentDirectory(), null, "check", "--ledger", TestSupport.SampleLedger, "--min", "loud");
        Assert.Equal(TraceApp.Usage, code2);
        Assert.Contains("--min", e2);
    }

    [Fact]
    public async Task Check_returns_1_when_there_are_errors()
    {
        using var l = new TempLedger();
        l.Write("features/F2611_001.yml", "id: \"F2611_001\"\nname: \"x\"\nstatus: \"?\"\n" + TempLedger.Stamp);
        var (code, o, _) = await Run(l.Dir, null, "check");
        Assert.Equal(TraceApp.CheckFailed, code);
        Assert.Contains("E_SCHEMA", o);
        Assert.Contains("features/F2611_001.yml", o);
    }

    [Fact]
    public async Task Ledger_is_found_from_the_option_then_env_then_cwd()
    {
        using var a = new TempLedger();
        using var empty = new TempLedger(withBase: false);
        var viaEnv = await Run(empty.Dir, k => k == LedgerLocator.EnvName ? a.Dir : null, "config");
        Assert.Equal(TraceApp.Ok, viaEnv.Code);
        Assert.Contains(a.Dir, viaEnv.Out);
        var viaCwd = await Run(a.Dir, null, "config");
        Assert.Contains(a.Dir, viaCwd.Out);
        var none = await Run(empty.Dir, null, "check");
        Assert.Equal(TraceApp.Usage, none.Code);
        Assert.Contains("台帳が見つかりません", none.Err);
        var notLedger = await Run(empty.Dir, null, "check", "--ledger", empty.Dir);
        Assert.Equal(TraceApp.Usage, notLedger.Code);
        Assert.Contains("ledger.yml がありません", notLedger.Err);
    }

    [Fact]
    public async Task Config_shows_roots_and_that_nothing_is_sent_out()
    {
        using var l = new TempLedger();
        l.Write("local.yml", $"user:\n  name: \"sample-user\"\nroots:\n  app: \"{l.Dir.Replace("\\", "\\\\")}\"\n");
        var (code, o, _) = await Run(l.Dir, null, "config");
        Assert.Equal(TraceApp.Ok, code);
        Assert.Contains("system: Test", o);
        Assert.Contains("利用者: sample-user", o);
        Assert.Contains("app: scm=git  lang=csharp", o);
        Assert.Contains("（local.yml）  あり", o);
        Assert.Contains("AI 補助: OFF", o);
        Assert.Contains("利用状況の送信: なし", o);
    }

    [Fact]
    public async Task Config_warns_when_a_root_path_is_not_set()
    {
        using var l = new TempLedger();
        var (_, o, _) = await Run(l.Dir, null, "config");
        Assert.Contains("パス未設定", o);
        Assert.Contains("利用者: （未設定", o);
    }

    [Fact]
    public async Task Check_on_a_newer_schema_ledger_is_read_only()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("ledger.yml", "schema: 9\nsystem: \"x\"\n");
        var (code, o, _) = await Run(l.Dir, null, "check");
        Assert.Equal(TraceApp.Ok, code);
        Assert.Contains("W_SCHEMA_NEWER", o);
        var (_, c, _) = await Run(l.Dir, null, "config");
        Assert.Contains("読み取り専用", c);
    }
}
