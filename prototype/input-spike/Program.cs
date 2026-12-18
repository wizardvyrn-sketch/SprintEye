// 検証プロト（使い捨て）: R-02「解析の入力の再現」の測定。
//   リポジトリのフォルダを、入力の再現の度合い（Config）を変えながら解析し、
//   エラー数・呼び出しの解決率・関数と辺の数・入口の検出を比べる。「full」（restore 済みの assets と obj の本物の生成コード）を基準にする。
// 使い方: dotnet run -c Release -- <リポジトリのフォルダ> [--detail]
//   FocusCoach は読み取りのみ。クリーンな取り出し（git archive）と作業ツリー（obj あり）の両方で動かす。

using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using InputSpike;

if (args.Length < 1) { Console.Error.WriteLine("usage: <repo dir> [--detail]"); return 2; }
Console.OutputEncoding = System.Text.Encoding.UTF8;
var dir = Path.GetFullPath(args[0]); var detail = args.Contains("--detail");
for (int i = 1; i < args.Length - 1; i++) if (args[i] == "--exclude") foreach (var x in args[i + 1].Split(',')) InputBuilder.Exclude.Add(x);

var configs = new[]
{
    new Config("baseline(旧)    host参照・固定using・NuGetなし・生成なし", RefMode.Host, PkgMode.None, GenMode.None, false),
    new Config("settings        参照パック+csproj設定、NuGetなし",      RefMode.Packs, PkgMode.None, GenMode.None, true),
    new Config("+nuget(cache)   +NuGetキャッシュ+nuspec",              RefMode.Packs, PkgMode.Cache, GenMode.None, true),
    new Config("+xaml           +XAMLから生成コードを合成",              RefMode.Packs, PkgMode.Cache, GenMode.Xaml, true),
    new Config("+assets         NuGetをassets.jsonで(XAMLあり)",        RefMode.Packs, PkgMode.Assets, GenMode.Xaml, true),
    new Config("runtime         SDKなしの代用: 共有ランタイム+cache+xaml", RefMode.Runtime, PkgMode.Cache, GenMode.Xaml, true),
    new Config("full(基準)      assets+obj本物の生成コード",            RefMode.Packs, PkgMode.Assets, GenMode.Real, true),
};

for (int i = 1; i < args.Length - 1; i++) if (args[i] == "--emit") { Emit.Run(dir, args[i + 1]); return 0; }   // R-03: 解析部品が返す形の確認（関数名が入る。リポジトリに入れない）
Console.WriteLine($"対象: {dir}");
Console.WriteLine($"dotnet ルート: {InputBuilder.DotnetRoot}");
var results = new List<Metrics>();
foreach (var c in configs)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var built = InputBuilder.BuildAll(dir, c);
    var m = Measure(c.Name, built); m.Seconds = sw.Elapsed.TotalSeconds; results.Add(m);
    if (Environment.GetEnvironmentVariable("DIAG") is { } want && c.Name.StartsWith(want))
        foreach (var b in built)
            foreach (var g in b.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).GroupBy(d => d.Id))
                Console.WriteLine($"  [{b.Project.Name}] {g.Key}×{g.Count()}: {g.First().GetMessage()}");
    if (detail)
    {
        Console.WriteLine($"\n== {c.Name}");
        foreach (var b in built) Console.WriteLine($"  {b.Project.Name,-28} tfm={b.Project.Tfm,-16} user={b.UserTrees.Count,3} gen={b.GeneratedTrees.Count,2} err={b.Compilation.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error),4}  {string.Join(" / ", b.Notes.Distinct())}  {string.Join(",", b.Stats.Select(kv => kv.Key + "=" + kv.Value))}");
    }
}

var full = results.First(r => r.Name.StartsWith("full"));
Console.WriteLine();
Console.WriteLine($"{"設定",-52} {"プロジェクト",6} {"エラー",6} {"呼出解決",9} {"候補のみ",8} {"未解決",6} {"関数",5} {"辺",5} {"辺の再現",8} {"辺の適合",8} {"入口",5} {"秒",5}");
foreach (var r in results)
{
    var recall = full.Edges.Count == 0 ? 0 : 100.0 * r.Edges.Count(full.Edges.Contains) / full.Edges.Count;
    var prec = r.Edges.Count == 0 ? 0 : 100.0 * r.Edges.Count(full.Edges.Contains) / r.Edges.Count;
    Console.WriteLine($"{r.Name,-52} {r.Projects,6} {r.Errors,6} {100.0 * r.Resolved / Math.Max(1, r.Calls),8:0.0}% {r.Candidate,8} {r.Unresolved,6} {r.Methods,5} {r.Edges.Count,5} {recall,7:0}% {prec,7:0}% {r.Entries.Count,5} {r.Seconds,5:0.0}");
}
Console.WriteLine();
foreach (var r in results) Console.WriteLine($"エラーの内訳 [{r.Name.Split(' ')[0]}]: {string.Join(", ", r.ErrIds.OrderByDescending(kv => kv.Value).Take(6).Select(kv => kv.Key + "×" + kv.Value))}");
Console.WriteLine();
Console.WriteLine($"トップレベルステートメント（基準）: 擬似の関数 {full.TopLevelMethods} 個から、ユーザーの関数への辺 {full.TopLevelEdges} 本");
Console.WriteLine("入口（基準）: " + string.Join(" | ", full.Entries.OrderBy(x => x)));
foreach (var r in results.Where(r => r != full))
{
    var miss = full.Entries.Except(r.Entries).ToList(); var extra = r.Entries.Except(full.Entries).ToList();
    if (miss.Count + extra.Count > 0) Console.WriteLine($"入口の差 [{r.Name.Split(' ')[0]}]: 不足 {miss.Count}{(miss.Count > 0 ? " (" + string.Join(", ", miss.Take(5)) + ")" : "")}  過剰 {extra.Count}{(extra.Count > 0 ? " (" + string.Join(", ", extra.Take(5)) + ")" : "")}");
}

// 暗黙の using の再現が obj の本物（GlobalUsings.g.cs）と合うか
Console.WriteLine();
Console.WriteLine("暗黙の using の再現 vs obj の GlobalUsings.g.cs:");
foreach (var csproj in Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories).Where(f => !InputBuilder.IsBuildDir(f)))
{
    var p = InputBuilder.ReadProject(csproj);
    if (!Directory.Exists(Path.Combine(p.Dir, "obj"))) { Console.WriteLine($"  {p.Name,-28} 本物なし（obj が無い）  再現: {string.Join(",", InputBuilder.ImplicitUsings(p, true))}"); continue; }
    var real = Directory.GetDirectories(Path.Combine(p.Dir, "obj"), "*", SearchOption.TopDirectoryOnly).SelectMany(d => Directory.Exists(Path.Combine(d, p.Tfm)) ? Directory.GetFiles(Path.Combine(d, p.Tfm), "*.GlobalUsings.g.cs").Where(f => !f.Contains("_wpftmp")) : Enumerable.Empty<string>()).FirstOrDefault();
    if (real is null) { Console.WriteLine($"  {p.Name,-28} 本物なし（obj が無い）  再現: {string.Join(",", InputBuilder.ImplicitUsings(p, true))}"); continue; }
    var want = Regex.Matches(File.ReadAllText(real), @"global using (?:global::)?([\w\.]+);").Select(m => m.Groups[1].Value).ToHashSet();
    var got = InputBuilder.ImplicitUsings(p, true).ToHashSet();
    Console.WriteLine($"  {p.Name,-28} {(want.SetEquals(got) ? "一致" : "不一致 不足=" + string.Join(",", want.Except(got)) + " 過剰=" + string.Join(",", got.Except(want)))} ({want.Count} 個)");
}
return 0;

static Metrics Measure(string name, List<Built> built)
{
    var m = new Metrics { Name = name, Projects = built.Count };
    var userMethods = new HashSet<string>();
    foreach (var b in built)
        foreach (var t in b.UserTrees)
        {
            var model = b.Compilation.GetSemanticModel(t);
            foreach (var n in t.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                if (model.GetDeclaredSymbol(n) is IMethodSymbol s) userMethods.Add(s.ToDisplayString());
        }
    foreach (var b in built)
    {
        foreach (var d in b.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)) { m.Errors++; m.ErrIds[d.Id] = m.ErrIds.GetValueOrDefault(d.Id) + 1; }
        foreach (var t in b.UserTrees)
        {
            var model = b.Compilation.GetSemanticModel(t); var root = t.GetRoot();
            foreach (var decl in root.DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
            {
                if (model.GetDeclaredSymbol(decl) is not IMethodSymbol owner) continue;
                m.Methods++; var from = owner.ToDisplayString();
                foreach (var call in decl.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
                {
                    var info = model.GetSymbolInfo(call); if (call is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } } && info.Symbol is null && info.CandidateSymbols.Length == 0) continue; m.Calls++;   // R-19: nameof は数えない
                    var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                    if (info.Symbol is not null) m.Resolved++; else if (syms.Length > 0) m.Candidate++; else { m.Unresolved++; if (Environment.GetEnvironmentVariable("UNRES") is not null) Console.Error.WriteLine($"  [未解決] {call.Kind()} {call.ToString().Split('(')[0].Trim()[..Math.Min(40, call.ToString().Split('(')[0].Trim().Length)]}"); }
                    foreach (var s in syms.OfType<IMethodSymbol>()) { var to = s.OriginalDefinition.ToDisplayString(); if (to != from && userMethods.Contains(to)) m.Edges.Add((from, to)); }
                }
                foreach (var asg in decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
                {
                    var rhs = model.GetSymbolInfo(asg.Right); var s = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                    if (s is not null && userMethods.Contains(s.OriginalDefinition.ToDisplayString()) && s.OriginalDefinition.ToDisplayString() != from) m.Edges.Add((from, s.OriginalDefinition.ToDisplayString()));
                }
                // 入口: static Main・On* の基底の上書き
                if (owner.Name == "Main" && owner.IsStatic) m.Entries.Add("Main: " + from);
                if (owner.IsOverride && owner.Name.StartsWith("On") && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 }) m.Entries.Add("override: " + from);
                if (owner.IsOverride && owner.Name == "ExecuteAsync" && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 }) m.Entries.Add("hosted: " + from);   // R-19
            }
            var globals = root.DescendantNodes().OfType<GlobalStatementSyntax>().ToList();
            if (globals.Count > 0)
            {
                m.Entries.Add("top-level: " + b.Project.Name);
                // トップレベルステートメントは関数宣言ではないので、擬似の関数 "<project>.<Main>$" として呼び出しを拾う
                var from = b.Project.Name + ".<Main>$"; m.Methods++; m.TopLevelMethods++;
                foreach (var call in globals.SelectMany(g => g.DescendantNodes()).Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
                {
                    var info = model.GetSymbolInfo(call); if (call is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } } && info.Symbol is null && info.CandidateSymbols.Length == 0) continue; m.Calls++;   // R-19: nameof は数えない
                    var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                    if (info.Symbol is not null) m.Resolved++; else if (syms.Length > 0) m.Candidate++; else m.Unresolved++;
                    foreach (var s in syms.OfType<IMethodSymbol>()) { var to = s.OriginalDefinition.ToDisplayString(); if (userMethods.Contains(to)) { m.Edges.Add((from, to)); m.TopLevelEdges++; } }
                }
            }
        }
        // 生成コードの Main（WPF の App.g.cs など）
        foreach (var t in b.GeneratedTrees)
        {
            var model = b.Compilation.GetSemanticModel(t);
            foreach (var n in t.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(n => n.Identifier.Text == "Main"))
                if (model.GetDeclaredSymbol(n) is IMethodSymbol s && s.IsStatic) m.Entries.Add("Main: " + s.ToDisplayString());
        }
    }
    return m;
}

class Metrics
{
    public string Name = ""; public int TopLevelMethods, TopLevelEdges, Projects, Errors, Calls, Resolved, Candidate, Unresolved, Methods; public double Seconds;
    public Dictionary<string, int> ErrIds = new(); public HashSet<(string, string)> Edges = new(); public HashSet<string> Entries = new();
}
