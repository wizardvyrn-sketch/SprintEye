// 使い捨ての検証プロト(spec 04 §4.2 / 02 §2.1 の「解析部品が返す形」の確かめ)。MVP のコードではない。
//
// 確かめたいこと:
//   1. MSBuild を使わず「ソースだけ」を CSharpCompilation にして、Linux(クラウド)でも C# の呼び出し関係が取れるか
//   2. WPF の参照が無い状態(Linux)で、どこまで「確実」な辺が取れ、どれだけ「推定」「未解決」になるか
//   3. 入口(XAML のイベント/コマンド、イベント購読、Main)から、機能候補の大きさ(届く関数の数)がどうなるか
//
// 使い方: dotnet run -c Release -- [--json out.json] <dir> [<dir> ...]
//   dir: 解析する C# ソースのフォルダ(bin/obj は除く)。XAML も同じ dir から探す。
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

string? jsonOut = null;
var dirs = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--json" && i + 1 < args.Length) jsonOut = args[++i];
    else if (args[i] == "--no-implicit-usings") { }
    else dirs.Add(args[i]);
}
if (dirs.Count == 0) { Console.Error.WriteLine("usage: RoslynEntrySpike [--json out.json] <dir>..."); return 2; }

static bool IsBuildDir(string p) => p.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
    .Any(s => s is "bin" or "obj" or ".git" or "node_modules");

var csFiles = dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories)).Where(f => !IsBuildDir(f)).Distinct().ToList();
var xamlFiles = dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.xaml", SearchOption.AllDirectories)).Where(f => !IsBuildDir(f)).Distinct().ToList();

var trees = csFiles.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f)).ToList();

// csproj の <ImplicitUsings>enable</ImplicitUsings> は、ソースに現れない `global using` を足す。MSBuild を使わない解析では自分で再現する必要がある。
// (これを忘れるとほぼ全部の型が未解決になる。--no-implicit-usings で効果を比べられる)
var csprojs = dirs.SelectMany(d => Directory.EnumerateFiles(d, "*.csproj", SearchOption.AllDirectories)).Where(f => !IsBuildDir(f)).ToList();
bool implicitUsings = !Environment.GetCommandLineArgs().Contains("--no-implicit-usings")
    && csprojs.Any(f => Regex.IsMatch(File.ReadAllText(f), @"<ImplicitUsings>\s*enable\s*</ImplicitUsings>", RegexOptions.IgnoreCase));
if (implicitUsings)
    trees.Add(CSharpSyntaxTree.ParseText(string.Join("\n", new[] { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" }.Select(n => $"global using global::{n};")), path: "<implicit-usings>"));
var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
var refs = tpa.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToList();   // .NET の基本ライブラリだけ。WPF なし
var comp = CSharpCompilation.Create("spike", trees, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

// ---- 1. 宣言(メソッド・コンストラクタ)を集める ----
var methods = new Dictionary<string, MethodInfo>();                 // key -> 情報
var byName = new Dictionary<string, List<string>>();                // 単純名 -> key 群(名前だけの推定用)
var byTypeAndName = new Dictionary<(string type, string name), List<string>>();
foreach (var tree in trees)
{
    var model = comp.GetSemanticModel(tree);
    foreach (var node in tree.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
    {
        if (model.GetDeclaredSymbol(node) is not IMethodSymbol sym) continue;
        var key = sym.ToDisplayString();
        var line = node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
        methods[key] = new MethodInfo(key, sym.Name, sym.ContainingType?.ToDisplayString() ?? "", tree.FilePath, line);
        (byName.TryGetValue(sym.Name, out var l1) ? l1 : byName[sym.Name] = new()).Add(key);
        var tk = (sym.ContainingType?.ToDisplayString() ?? "", sym.Name);
        (byTypeAndName.TryGetValue(tk, out var l2) ? l2 : byTypeAndName[tk] = new()).Add(key);
    }
}

// ---- 2. 呼び出し関係(辺)を集める。確実 / 推定 / 外部 / 未解決 ----
var edges = new Dictionary<string, List<Edge>>();
int certain = 0, inferred = 0, external = 0, unresolved = 0;
var entries = new List<Entry>();
foreach (var tree in trees)
{
    var model = comp.GetSemanticModel(tree);
    foreach (var decl in tree.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
    {
        if (model.GetDeclaredSymbol(decl) is not IMethodSymbol owner) continue;
        var from = owner.ToDisplayString();
        void Add(string to, bool isCertain)
        {
            (edges.TryGetValue(from, out var l) ? l : edges[from] = new()).Add(new Edge(to, isCertain));
            if (isCertain) certain++; else inferred++;
        }
        void Resolve(SyntaxNode call, string simpleName)
        {
            var info = model.GetSymbolInfo(call);
            var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
            if (syms.Length > 0)
            {
                foreach (var s in syms.OfType<IMethodSymbol>())
                {
                    var k = s.OriginalDefinition.ToDisplayString();
                    if (methods.ContainsKey(k))
                    {
                        // 仮想・抽象・インターフェイス経由は実行時にどれが呼ばれるか分からないので「推定」
                        bool dispatch = s.IsVirtual || s.IsAbstract || s.ContainingType?.TypeKind == TypeKind.Interface;
                        Add(k, info.Symbol is not null && !dispatch);
                    }
                    else external++;
                }
                return;
            }
            // 型が解決できない(WPF の型など)。名前が同じソース内のメソッドへ「推定」の辺、無ければ未解決
            if (byName.TryGetValue(simpleName, out var same)) foreach (var k in same) Add(k, false);
            else unresolved++;
        }
        foreach (var inv in decl.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = inv.Expression switch { MemberAccessExpressionSyntax m => m.Name.Identifier.Text, IdentifierNameSyntax i => i.Identifier.Text, _ => "" };
            Resolve(inv, name);
        }
        foreach (var oc in decl.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>())
            Resolve(oc, (oc as ObjectCreationExpressionSyntax)?.Type.ToString() ?? "");

        // イベント購読 `x.Event += Handler` : ハンドラは実行時に呼ばれる「入口」
        foreach (var asg in decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
        {
            var rhs = model.GetSymbolInfo(asg.Right);
            var target = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
            if (target is not null && methods.ContainsKey(target.OriginalDefinition.ToDisplayString()))
                entries.Add(new Entry("event-subscription", target.OriginalDefinition.ToDisplayString(), true, $"{asg.Left} += ..."));
        }
        if (owner is { Name: "Main", IsStatic: true }) entries.Add(new Entry("main", from, true, ""));
    }
}

// ---- 3. XAML の入口(イベントハンドラ名・コマンドの結び付け) ----
int xamlHandlers = 0, xamlHandlersMissing = 0, xamlCommands = 0, xamlCommandsMissing = 0;
var ident = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
var bindCmd = new Regex(@"\{\s*Binding\s+(?:Path\s*=\s*)?([A-Za-z_][A-Za-z0-9_\.]*)");
foreach (var x in xamlFiles)
{
    XDocument doc;
    try { doc = XDocument.Load(x); } catch { continue; }
    XNamespace xns = "http://schemas.microsoft.com/winfx/2006/xaml";
    var cls = doc.Root?.Attribute(xns + "Class")?.Value;
    foreach (var el in doc.Descendants())
        foreach (var at in el.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != xns))
        {
            var v = at.Value.Trim();
            if (at.Name.LocalName == "Command" && bindCmd.Match(v) is { Success: true } m)
            {
                xamlCommands++;
                var prop = m.Groups[1].Value.Split('.').Last();
                // コマンドは ViewModel のプロパティ(ICommand)で、処理本体はコマンドに渡したメソッド。名前から推定できる範囲だけ拾う
                var hit = byName.TryGetValue(prop, out var ks) ? ks : (byName.TryGetValue(prop.Replace("Command", ""), out var ks2) ? ks2 : null);
                if (hit is null) xamlCommandsMissing++;
                else foreach (var k in hit) entries.Add(new Entry("xaml-command", k, false, $"{Path.GetFileName(x)} Command={prop}"));
            }
            else if (ident.IsMatch(v) && cls is not null && at.Name.LocalName is not ("Name" or "Style" or "Text" or "Content" or "Header" or "Title" or "Source" or "Margin"))
            {
                if (byTypeAndName.TryGetValue((cls, v), out var ks))
                {
                    xamlHandlers++;
                    foreach (var k in ks) entries.Add(new Entry("xaml-event", k, true, $"{Path.GetFileName(x)} {at.Name.LocalName}={v}"));
                }
                else if (at.Name.LocalName is "Click" or "Loaded" or "Closing" or "Closed" or "Startup" or "SelectionChanged" or "TextChanged" or "KeyDown" or "Checked" or "Unchecked")
                    xamlHandlersMissing++;
            }
        }
}

// ---- 4. 入口ごとに届く関数を数える(機能候補の大きさ) ----
HashSet<string> Reach(string start, bool certainOnly)
{
    var seen = new HashSet<string> { start };
    var q = new Queue<string>(); q.Enqueue(start);
    while (q.Count > 0)
        if (edges.TryGetValue(q.Dequeue(), out var es))
            foreach (var e in es) if ((!certainOnly || e.Certain) && seen.Add(e.To)) q.Enqueue(e.To);
    return seen;
}
var distinctEntries = entries.GroupBy(e => (e.Kind, e.Method)).Select(g => g.First()).ToList();
var rows = distinctEntries.Select(e => new
{
    e.Kind, e.Method, e.Certain, e.Note,
    File = Path.GetFileName(methods[e.Method].File), Line = methods[e.Method].Line,
    ReachCertain = Reach(e.Method, true).Count, ReachAll = Reach(e.Method, false).Count,
}).OrderByDescending(r => r.ReachAll).ToList();

var errors = comp.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
var errorTop = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).GroupBy(d => d.Id).OrderByDescending(g => g.Count()).Take(5).Select(g => $"{g.Key}x{g.Count()}");

Console.WriteLine($"files: {csFiles.Count} cs / {xamlFiles.Count} xaml   methods+ctors: {methods.Count}");
Console.WriteLine($"edges: certain={certain} inferred={inferred}  (external calls skipped={external}, unresolved={unresolved})");
Console.WriteLine($"compile errors (WPF 等の参照なしによる): {errors}  top: {string.Join(", ", errorTop)}");
Console.WriteLine($"xaml: events matched={xamlHandlers} (missing known-event names={xamlHandlersMissing}), commands={xamlCommands} (name-unmatched={xamlCommandsMissing})");
Console.WriteLine($"entries: {rows.Count}  " + string.Join(", ", rows.GroupBy(r => r.Kind).Select(g => $"{g.Key}={g.Count()}")));
Console.WriteLine("top entries by reach (certain-only / all):");
foreach (var r in rows.Take(12)) Console.WriteLine($"  [{r.Kind}{(r.Certain ? "" : "?")}] {r.ReachCertain,4}/{r.ReachAll,4}  {r.Method}  ({r.File}:{r.Line})");

if (jsonOut is not null)
{
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(new { files = csFiles.Count, methods = methods.Count, certain, inferred, external, unresolved, errors, entries = rows },
        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    Console.WriteLine($"wrote {jsonOut}");
}
return 0;

record MethodInfo(string Key, string Name, string Type, string File, int Line);
record Edge(string To, bool Certain);
record Entry(string Kind, string Method, bool Certain, string Note);
