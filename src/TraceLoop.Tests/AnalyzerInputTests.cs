using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Analysis;

namespace TraceLoop.Tests;

/// <summary>0.88A [仮案-77]: csproj の読み方（複数の TFM・条件・Compile の Include/Remove・Web SDK・netstandard）。題材は架空の小さなプロジェクト。</summary>
public sealed class AnalyzerInputTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("traceloop-input-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    void Write(string rel, string text) { var p = Path.Combine(_dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
    AnalysisResult Run(params string[] exclude) => CSharpAnalyzer.Analyze("app", _dir, exclude);
    static List<string> Names(AnalysisResult r) => [.. r.Symbols.Select(s => s.Symbol.Split('(')[0][2..]).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData("'$(TargetFramework)' == 'net10.0'", true)]
    [InlineData("'$(TargetFramework)' == 'NET10.0'", true)]                      // 大文字小文字は区別しない（MSBuild と同じ）
    [InlineData("'$(TargetFramework)' != 'net10.0'", false)]
    [InlineData("'$(Configuration)|$(Platform)' == 'Debug|AnyCPU'", true)]
    [InlineData("'$(Configuration)' == 'Release'", false)]
    [InlineData("'$(X)' == 'a or b'", true)]                                      // 引用符の中の or はつなぎではない
    [InlineData("'$(TargetFramework)' == 'net9.0' or '$(X)' == 'a or b'", true)]
    [InlineData("'$(TargetFramework)' == 'net9.0' and '$(Unknown)' == 'x'", false)] // 片方が偽なら決まる
    [InlineData("'$(TargetFramework)' == 'net10.0' or '$(Unknown)' == 'x'", true)]
    [InlineData("'$(TargetFramework)' == 'net10.0' and '$(Unknown)' == 'x'", null)]
    [InlineData("'$(Unknown)' == ''", null)]
    [InlineData("$(TargetFramework.StartsWith('net10'))", null)]
    [InlineData("('$(X)' == 'a or b')", null)]
    public void Conditions_are_evaluated_or_reported_as_unknown(string condition, bool? expected) =>
        Assert.Equal(expected, MsBuildCondition.Eval(condition, new Dictionary<string, string> { ["X"] = "a or b" }, "net10.0"));

    [Fact]
    public void Files_of_every_target_framework_are_analysed_once()
    {
        Write("App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net10.0;net9.0</TargetFrameworks></PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'"><DefineConstants>TEN</DefineConstants></PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' == 'net10.0'"><Compile Remove="OnlyNine.cs;gone/**/*.cs" /></ItemGroup>
              <ItemGroup Condition="'$(TargetFramework)' != 'net10.0'"><Compile Remove="OnlyTen.cs;gone\**\*.cs" /></ItemGroup>
            </Project>
            """);
        Write("Shared.cs", "class Shared { public static void Hit() { }\n void Go() { Hit(); }\n#if TEN\n void Ten() { }\n#endif\n}");
        Write("OnlyTen.cs", "class OnlyTen { void A() { Shared.Hit(); System.Console.WriteLine(); } }");
        Write("OnlyNine.cs", "class OnlyNine { void B() { Shared.Hit(); System.Console.WriteLine(); } }");
        Write("gone/deep/Gone.cs", "class Gone { void C() { } }");                    // どちらの TFM でも外れている
        var r = Run();
        Assert.Equal(["OnlyNine.B", "OnlyTen.A", "Shared.Go", "Shared.Hit", "Shared.Ten"], Names(r));
        Assert.Equal(["net10.0", "net9.0"], r.Input.Projects.Select(p => p.Tfm));     // 主は先頭
        Assert.Equal([2, 1], r.Input.Projects.Select(p => p.SourceFiles));             // 共有のファイルは主だけで数える
        Assert.Equal(1, Assert.Single(r.Calls, c => c.From.Contains("Shared.Go")).Count);
        Assert.Contains(r.Calls, c => c.From.Contains("OnlyNine.B") && c.To.Contains("Shared.Hit"));
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Assert.Contains(r.Input.Projects[0].Notes, n => n.Contains("先頭 net10.0") && n.Contains("net9.0"));
    }

    /// <summary>0.91A [仮案-83]: 主の TFM で無効な #if の側も読む。件数と質・既にある関数の指紋・呼び出しの回数は変えない。</summary>
    [Fact]
    public void The_other_side_of_if_directives_adds_functions_calls_and_data_without_changing_the_counts()
    {
        const string proj = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFrameworks>net10.0{0}</TargetFrameworks></PropertyGroup><PropertyGroup Condition=\"'$(TargetFramework)' == 'net10.0'\"><DefineConstants>TEN</DefineConstants></PropertyGroup></Project>";
        Write("Mix.cs", "class Mix {\n int seen;\n static void Hit() { }\n static void OldHit() { }\n void Go() { Hit();\n#if TEN\n Hit();\n#else\n OldHit(); seen = 1; Missing.Call();\n#endif\n }\n#if !TEN\n void OnlyOld() { Hit(); }\n#endif\n}");
        Write("Plain.cs", "class Plain { void A() { System.Console.WriteLine(); } }");
        Write("App.csproj", proj.Replace("{0}", ""));
        var one = Run();
        Write("App.csproj", proj.Replace("{0}", ";net9.0;net8.0"));
        var r = Run();
        Assert.Equal(["Mix.Go", "Mix.Hit", "Mix.OldHit", "Plain.A"], Names(one));
        Assert.Equal(["Mix.Go", "Mix.Hit", "Mix.OldHit", "Mix.OnlyOld", "Plain.A"], Names(r));
        AnalysisSymbol Go(AnalysisResult x) => x.Symbols.Single(s => s.Symbol.Contains("Mix.Go"));
        Assert.Equal(Go(one).Hash, Go(r).Hash);
        Assert.Contains("oldhit", Go(r).Terms!);                                                    // 語でも探せる
        Assert.Equal(2, Assert.Single(r.Calls, c => c.From.Contains("Mix.Go") && c.To.Contains("Mix.Hit")).Count);   // 二重に数えない
        Assert.Contains(r.Calls, c => c.From.Contains("Mix.Go") && c.To.Contains("Mix.OldHit"));
        Assert.Contains(r.Calls, c => c.From.Contains("Mix.OnlyOld") && c.To.Contains("Mix.Hit"));
        Assert.Contains(r.Data, d => d.Symbol.Contains("Mix.Go") && d.Access == "write");
        Assert.Equal((one.Input.Calls, one.Input.UnresolvedCalls), (r.Input.Calls, r.Input.UnresolvedCalls));   // Missing.Call は数えない
        Assert.Equal(["net10.0", "net9.0"], r.Input.Projects.Select(p => p.Tfm));                   // net8.0 は net9.0 と同じ形なので読み直さない
        Assert.Contains(r.Input.Projects[1].Notes, n => n.Contains("#if の別の側を読んだファイル 1 件"));
    }

    [Fact]
    public void A_single_target_framework_wins_and_unknown_conditions_are_noted()
    {
        Write("Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        Write("App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFrameworks>net9.0;net10.0</TargetFrameworks></PropertyGroup>
              <PropertyGroup Condition="Exists('x')"><Nullable>enable</Nullable></PropertyGroup>
            </Project>
            """);
        Write("A.cs", "class A { void M() { } }");
        var p = Assert.Single(Run().Input.Projects);
        Assert.Equal("net10.0", p.Tfm);
        Assert.Contains(p.Notes, n => n.Contains("評価できない条件") && n.Contains("Exists('x')"));   // 黙って捨てない
    }

    [Fact]
    public void Linked_files_belong_to_one_project()
    {
        const string head = "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup>";
        Write("a/A.csproj", head + "<Compile Include=\"..\\shared\\*.cs\" Exclude=\"..\\shared\\Not.cs\" /><Compile Include=\"..\\c\\InC.cs\" /><Compile Include=\"..\\missing.cs\" /></ItemGroup></Project>");
        Write("b/B.csproj", head + "<Compile Include=\"..\\shared\\Bugs.cs\" Link=\"Bugs.cs\" /></ItemGroup></Project>");
        Write("c/C.csproj", head + "</ItemGroup></Project>");
        Write("a/UseA.cs", "class UseA { void M() { Bugs.On(); InC.X(); } }");
        Write("b/UseB.cs", "class UseB { void M() { Bugs.On(); } }");
        Write("c/InC.cs", "class InC { public static void X() { Y(); }\n static void Y() { } }");
        Write("shared/Bugs.cs", "class Bugs { public static void On() { Off(); }\n static void Off() { } }");
        Write("shared/Not.cs", "class Not { void N() { } }");
        var r = Run();
        Assert.Equal(["Bugs.Off", "Bugs.On", "InC.X", "InC.Y", "UseA.M", "UseB.M"], Names(r));
        Assert.Equal(1, Assert.Single(r.Calls, c => c.From.Contains("Bugs.On")).Count);       // 2 つのプロジェクトに入っても 1 回
        Assert.Equal(1, Assert.Single(r.Calls, c => c.From.Contains("InC.X")).Count);
        Assert.Equal("C", r.Symbols.Single(s => s.Symbol.Contains("InC.X")).Project);           // フォルダの持ち主を優先
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Assert.Contains(r.Input.Projects.Single(p => p.Name == "A").Notes, n => n.Contains("missing.cs"));
    }

    [Fact]
    public void Web_sdk_gets_its_usings_and_references()
    {
        Write("Srv.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>");
        Write("Program.cs", "var b = WebApplication.CreateBuilder(args); var app = b.Build(); app.MapGet(\"/\", () => \"x\"); app.Run();");
        var r = Run();
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Assert.Empty(r.Input.Projects.Single().Errors);
    }

    [Fact]
    public void Netstandard_projects_resolve_and_flow_into_net_projects()
    {
        Write("lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>netstandard2.0</TargetFramework></PropertyGroup></Project>");
        Write("lib/L.cs", "using System.Linq;\npublic class L {\n#if NETSTANDARD2_0\n public static int N() { return new[] { 1 }.Count(); }\n#endif\n}");
        Write("app/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"..\\lib\\Lib.csproj\" /></ItemGroup></Project>");
        Write("app/P.cs", "class P { static void Main() { System.Console.WriteLine(L.N()); } }");
        var r = Run();
        Assert.Equal(0, r.Input.UnresolvedCalls);
        Assert.Contains(r.Calls, c => c.From.Contains("P.Main") && c.To.Contains("L.N") && c.Certainty == "確実");
    }
}
