using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Analysis;

namespace TraceLoop.Tests;

/// <summary>C# の解析部品（spec 02 §2.5）。架空の小さなサンプル（samples/csharp-mini）と、その場で作る小さなプロジェクトで確かめる。golden の完全一致は samples/csharp-mini/check.py。</summary>
public class AnalyzerTests
{
    static string Mini(string v) => Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", v);

    static string TempProject(Action<string> fill)
    {
        var d = Path.Combine(Path.GetTempPath(), "traceloop-an-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
        fill(d);
        return d;
    }

    static void Rm(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }

    static AnalysisResult Run(string dir, IEnumerable<string>? exclude = null) => CSharpAnalyzer.Analyze("app", dir, exclude ?? []);

    [Fact]
    public void Sample_project_yields_symbols_calls_data_entries_and_branches()
    {
        var r = Run(Mini("v1"));
        Assert.Equal("良好", r.Input.Level);
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Assert.Equal(15, r.Symbols.Count);
        Assert.Contains(r.Entries, e => e.Kind == "main" && e.Symbol.Contains("Program.Main"));
        Assert.Contains(r.Calls, c => c.Certainty == "推定" && c.Via == "dispatch");       // インターフェース経由は推定
        Assert.Contains(r.Calls, c => c.Certainty == "確実" && c.Via == "direct");
        Assert.Contains(r.Calls, c => c.Via == "event");                                     // Changed += OnChanged
        Assert.Contains(r.Data, d => d.Access == "write");
        Assert.Equal(6, r.Branches.Count);
        Assert.Contains(r.Branches, b => b.Kind == "loop" && b.Locator.StartsWith("foreach ("));
        Assert.All(r.Symbols, s => Assert.Matches("^v1:[0-9a-f]{12}$", s.Hash));
        Assert.All(r.Branches, b => Assert.DoesNotContain("\n", b.Locator));   // 条件は 1 行・行番号を持たない
        Assert.Equal("analysis/1", r.Schema);
    }

    [Fact]
    public void Project_references_are_followed_across_a_middle_project()
    {
        var r = Run(Mini("v1"));   // Cli は Report だけを参照し、Core は Report 経由
        Assert.Contains(r.Input.Projects, p => p.Name == "MiniApp.Cli" && p.Errors.Count == 0);
        Assert.Contains(r.Calls, c => c.From.Contains("Cli.Program") && c.To.Contains("MemoReport"));
    }

    [Fact]
    public void Output_is_deterministic_and_round_trips_through_json()
    {
        var a = Run(Mini("v2")); var b = Run(Mini("v2"));
        Assert.Equal(a.ToJson(), b.ToJson());
        var back = AnalysisResult.FromJson(a.ToJson());
        Assert.Equal(a.Symbols.Count, back.Symbols.Count);
        Assert.Equal(a.Branches.Select(x => x.Locator), back.Branches.Select(x => x.Locator));
        Assert.Equal(a.Source.Tree, back.Source.Tree);
    }

    [Fact]
    public void Whitespace_and_comments_do_not_change_the_symbol_hash_but_a_real_change_does()
    {
        var d = TempProject(dir => File.WriteAllText(Path.Combine(dir, "A.cs"), "namespace N; public static class A { public static int F(int x) { return x + 1; } public static int G() { return 2; } }\n"));
        var before = Run(d);
        File.WriteAllText(Path.Combine(d, "A.cs"), "namespace N;\r\n// コメントを足した\r\npublic static class A\r\n{\r\n    public static int F(int x)\r\n    {\r\n        /* 空白と改行を変えた */\r\n        return x   +   1;\r\n    }\r\n    public static int G() { return 2; }\r\n}\r\n");
        var same = Run(d);
        string H(AnalysisResult r, string n) => r.Symbols.Single(s => s.Symbol.Contains("A." + n)).Hash;
        Assert.Equal(H(before, "F"), H(same, "F"));
        Assert.Equal(H(before, "G"), H(same, "G"));
        Assert.NotEqual(before.Source.Tree, same.Source.Tree);   // ファイルの中身は変わっているので、版（tree）は変わる
        File.WriteAllText(Path.Combine(d, "A.cs"), "namespace N; public static class A { public static int F(int x) { return x + 2; } public static int G() { return 2; } }\n");
        var changed = Run(d);
        Assert.NotEqual(H(before, "F"), H(changed, "F"));         // 本体を変えた関数だけが変わる
        Assert.Equal(H(before, "G"), H(changed, "G"));
        Rm(d);
    }

    [Fact]
    public void Nameof_is_not_counted_as_an_unresolved_call()
    {
        var d = TempProject(dir => File.WriteAllText(Path.Combine(dir, "A.cs"), "namespace N; public static class A { public static string F() { return nameof(A) + nameof(F); } }\n"));
        var r = Run(d);
        Assert.Equal(0, r.Input.Calls);
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Rm(d);
    }

    [Fact]
    public void Exclude_patterns_and_build_folders_are_left_out_and_the_tree_hash_ignores_them()
    {
        var d = TempProject(dir =>
        {
            File.WriteAllText(Path.Combine(dir, "A.cs"), "namespace N; public static class A { public static int F() { return 1; } }\n");
            Directory.CreateDirectory(Path.Combine(dir, "gen")); File.WriteAllText(Path.Combine(dir, "gen", "B.cs"), "namespace N; public static class B { public static int G() { return 1; } }\n");
            Directory.CreateDirectory(Path.Combine(dir, "bin")); File.WriteAllText(Path.Combine(dir, "bin", "C.cs"), "namespace N; public static class C { public static int H() { return 1; } }\n");
        });
        var all = Run(d);
        Assert.Contains(all.Symbols, s => s.Symbol.Contains("B.G"));        // 除外の指定がなければ入る
        Assert.DoesNotContain(all.Symbols, s => s.Symbol.Contains("C.H"));  // bin は常に外す
        var excluded = Run(d, ["gen/**"]);
        Assert.DoesNotContain(excluded.Symbols, s => s.Symbol.Contains("B.G"));
        Assert.Contains(excluded.Symbols, s => s.Symbol.Contains("A.F"));
        Assert.NotEqual(all.Source.Tree, excluded.Source.Tree);
        File.WriteAllText(Path.Combine(d, "gen", "B.cs"), "namespace N; public static class B { public static int G() { return 99; } }\n");
        Assert.Equal(excluded.Source.Tree, Run(d, ["gen/**"]).Source.Tree);   // 除外したファイルが変わっても、版は動かない
        Rm(d);
    }

    [Fact]
    public void Branch_kinds_cover_if_switch_loop_catch_ternary_and_coalesce()
    {
        var d = TempProject(dir => File.WriteAllText(Path.Combine(dir, "A.cs"), """
            namespace N;
            public static class A
            {
                public static int F(int x, string? s)
                {
                    if (x > 0) { }
                    switch (x) { case 1: break; default: break; }
                    var y = x switch { 1 => 2, _ => 3 };
                    for (int i = 0; i < x; i++) { }
                    while (x > 10) x--;
                    try { } catch (System.Exception) { }
                    var z = x > 1 ? 1 : 2;
                    return (s ?? "").Length + y + z;
                }
            }
            """));
        var kinds = Run(d).Branches.GroupBy(b => b.Kind).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, kinds["if"]);
        Assert.Equal(4, kinds["switch"]);    // switch 文の 2 つの節 + switch 式の 2 つの腕
        Assert.Equal(2, kinds["loop"]);
        Assert.Equal(1, kinds["catch"]);
        Assert.Equal(1, kinds["ternary"]);
        Assert.Equal(1, kinds["other"]);     // ??
        Rm(d);
    }

    [Fact]
    public void Missing_package_and_unresolved_input_are_reported_not_hidden()
    {
        var d = TempProject(dir =>
        {
            File.WriteAllText(Path.Combine(dir, "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><PackageReference Include=\"No.Such.Package\" Version=\"1.0.0\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "A.cs"), "namespace N; public static class A { public static void F() { Missing.Api.Call(); Missing.Api.Call(); } }\n");
        });
        var r = Run(d);
        var p = Assert.Single(r.Input.Projects);
        Assert.Contains(p.Notes, n => n.Contains("No.Such.Package"));
        Assert.True(r.Input.UnresolvedCalls >= 2);
        Assert.NotEqual("良好", r.Input.Level);   // 入力が足りないときは、結果に警告が付く品質になる
        Rm(d);
    }

    [Theory]
    [InlineData(0, 0, "良好")]
    [InlineData(1000, 9, "良好")]
    [InlineData(1000, 10, "低下")]
    [InlineData(1000, 49, "低下")]
    [InlineData(1000, 50, "不良")]
    public void Input_quality_thresholds(int calls, int unresolved, string expected) => Assert.Equal(expected, AnalysisResult.LevelOf(calls, unresolved));
}
