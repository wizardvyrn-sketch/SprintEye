using Microsoft.Data.Sqlite;
using TraceLoop.Analyzers.CSharp;
using TraceLoop.Cli;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

static class TmpCopy
{
    public static string Ledger(string prefix)
    {
        var d = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8]);
        Cp(TestSupport.SampleLedger, d);
        return d;
    }

    static void Cp(string s, string t)
    {
        Directory.CreateDirectory(t);
        foreach (var f in Directory.GetFiles(s)) File.Copy(f, Path.Combine(t, Path.GetFileName(f)), true);
        foreach (var x in Directory.GetDirectories(s)) Cp(x, Path.Combine(t, Path.GetFileName(x)));
    }

    public static void Rm(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }
}

/// <summary>解析結果の保存（索引の an_* 表。spec 03 §3.6.15）。</summary>
public class AnalysisStoreTests
{
    static AnalysisResult Mini(string v) => CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", v), []);

    [Fact]
    public void Stored_analysis_loads_back_with_the_same_content()
    {
        var d = TmpCopy.Ledger("traceloop-an-"); var index = new LedgerIndex(d);
        var r = Mini("v1");
        index.StoreAnalysis(r, DateTimeOffset.Now, 5);
        var st = index.GetAnalysisState("app")!;
        Assert.Equal((r.Symbols.Count, r.Source.Tree, "良好"), (st.Symbols, st.Tree, st.Level));
        var g = index.LoadGraph("app")!;
        Assert.Equal(r.Symbols.Select(s => (s.Symbol, s.Hash, s.File, s.Fp)).Order(), g.Symbols.Select(s => (s.Symbol, s.Hash, s.File, s.Fp)).Order());
        Assert.Equal(r.Calls.Count, g.Calls.Count);
        Assert.Equal(r.Data.Count, g.Data.Count);
        Assert.Equal(r.Entries.Count, g.Entries.Count);
        Assert.Equal(r.Branches.Select(b => b.Locator).Order(), g.Branches.Select(b => b.Locator).Order());
        Assert.Null(index.GetAnalysisState("other"));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void A_new_analysis_replaces_the_previous_one_for_that_root_only()
    {
        var d = TmpCopy.Ledger("traceloop-an-"); var index = new LedgerIndex(d);
        var v1 = Mini("v1");
        index.StoreAnalysis(v1, DateTimeOffset.Now, 5);
        index.StoreAnalysis(v1 with { Source = v1.Source with { Root = "second" } }, DateTimeOffset.Now, 5);
        Assert.Equal(v1.Symbols.Count * 2, index.Count("an_symbols"));   // 2 つの root が別々に入る
        var v2 = Mini("v2");
        index.StoreAnalysis(v2, DateTimeOffset.Now, 5);                   // app だけを置き換える
        Assert.Equal(v2.Symbols.Count + v1.Symbols.Count, index.Count("an_symbols"));
        Assert.Equal(2, index.Count("an_state"));
        Assert.Equal(v2.Source.Tree, index.GetAnalysisState("app")!.Tree);
        Assert.Equal(v1.Source.Tree, index.GetAnalysisState("second")!.Tree);   // もう一方は触らない
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Rebuilding_the_yaml_index_keeps_the_analysis_but_a_format_change_drops_only_the_analysis()
    {
        var d = TmpCopy.Ledger("traceloop-an-"); var index = new LedgerIndex(d);
        index.Refresh();
        var n = Mini("v1").Symbols.Count;
        index.StoreAnalysis(Mini("v1"), DateTimeOffset.Now, 5);
        index.Refresh(force: true);                                       // YAML の索引の作り直し
        Assert.Equal(n, index.Count("an_symbols"));
        Assert.True(index.Count("entities") > 0);

        using (var c = new SqliteConnection($"Data Source={index.DbPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "update meta set value='0' where key='an_format'";   // 古い形式の解析結果を模す
            cmd.ExecuteNonQuery();
        }
        index.Refresh();
        Assert.Equal(0, index.Count("an_symbols"));                       // 解析結果だけが消える（再解析が要る）
        Assert.True(index.Count("entities") > 0);                         // YAML の索引は残る
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Graph_is_null_before_any_analysis()
    {
        var d = TmpCopy.Ledger("traceloop-an-"); var index = new LedgerIndex(d);
        Assert.Null(index.LoadGraph("app"));
        index.Refresh();
        Assert.Null(index.LoadGraph("app"));
        TmpCopy.Rm(d);
    }
}

public class ScanReverseCliTests
{
    static async Task<(int Code, string Out, string Err)> Run(string cwd, Func<string, string?>? env, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await TraceApp.RunAsync(args, o, e, env ?? (k => k == "TRACELOOP_LOG" ? "off" : null), cwd);
        return (code, o.ToString(), e.ToString());
    }

    static (string Ledger, string Src) Setup(string lang = "csharp", string? code = null, bool badPackage = true)
    {
        var d = TmpCopy.Ledger("traceloop-sr-");
        var src = Path.Combine(Path.GetTempPath(), "traceloop-srsrc-" + Path.GetFileName(d)[^8..]);
        Directory.CreateDirectory(src);
        var pkg = badPackage ? "<ItemGroup><PackageReference Include=\"No.Such.Package\" Version=\"1.0.0\" /></ItemGroup>" : "";
        File.WriteAllText(Path.Combine(src, "App.csproj"), $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>{pkg}</Project>");
        File.WriteAllText(Path.Combine(src, "A.cs"), code ?? "namespace N; public static class A { public static void F() { Missing.Api.Call(); Missing.Api.Call(); } }\n");
        File.WriteAllText(Path.Combine(d, "local.yml"), $"roots:\n  app: \"{src.Replace("\\", "\\\\")}\"\n");
        if (lang != "csharp") File.WriteAllText(Path.Combine(d, "ledger.yml"), File.ReadAllText(Path.Combine(d, "ledger.yml")).Replace("csharp", lang));
        return (d, src);
    }

    [Fact]
    public async Task Low_quality_input_is_reported_with_a_warning()
    {
        var (d, src) = Setup();
        var r = await Run(d, null, "scan", "--reverse", "--ledger", d);
        Assert.Equal(0, r.Code);
        Assert.Contains("入力の品質 不良", r.Out);
        Assert.Contains("警告: 解析の入力の品質が「不良」です", r.Out);
        TmpCopy.Rm(d); TmpCopy.Rm(src);
    }

    [Fact]
    public async Task A_language_without_an_analyzer_is_said_so_not_silently_skipped()
    {
        var (d, src) = Setup(lang: "python");
        var r = await Run(d, null, "scan", "--reverse", "--ledger", d);
        Assert.Equal(0, r.Code);
        Assert.Contains("解析部品はまだありません（C# のみ）", r.Out);
        Assert.Equal(0, new LedgerIndex(d).Count("an_state"));
        TmpCopy.Rm(d); TmpCopy.Rm(src);
    }

    [Fact]
    public async Task Scan_reverse_log_has_counts_and_level_but_no_symbol_names()
    {
        var (d, src) = Setup(code: "namespace N; public static class SecretClassName { public static int SecretMethodName() { return 1; } }\n", badPackage: false);
        var logs = Path.Combine(Path.GetTempPath(), "traceloop-srlog-" + Guid.NewGuid().ToString("N")[..8]);
        await Run(d, k => k == "TRACELOOP_LOG_DIR" ? logs : null, "scan", "--reverse", "--ledger", d);
        var text = string.Join("\n", Directory.EnumerateFiles(logs, "*.jsonl").SelectMany(f => TraceLog.ReadLinesShared(f)));
        Assert.Contains("\"ev\":\"scan.done\"", text);
        Assert.Contains("\"symbols\":1", text);
        Assert.DoesNotContain("SecretClassName", text);
        Assert.DoesNotContain("SecretMethodName", text);
        TmpCopy.Rm(d); TmpCopy.Rm(src); TmpCopy.Rm(logs);
    }
}
