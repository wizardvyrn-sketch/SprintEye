// 検証プロト（使い捨て）: R-03 の「解析部品が返す形」（spec 02 §2.4、docs/spec/schema/analysis.schema.json）を、
// FocusCoach から実際に作れるかの確認。入力の再現（InputBuilder）で組んだ Compilation から、
// symbols / entries / calls / data / diagnostics を JSON にする。出力には関数名が入るのでリポジトリに入れない。

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace InputSpike;

public static class Emit
{
    // 本体の指紋（tokenbag/1）: トークンの文字列を 32 ビットのハッシュ（FNV-1a）にして並べ替えた多重集合。2 つの指紋から Dice 係数を求められる
    static string Bag(IEnumerable<string> toks)
    {
        var hs = toks.Select(t => { uint h = 2166136261; foreach (var b in Encoding.UTF8.GetBytes(t)) { h ^= b; h *= 16777619; } return h; }).OrderBy(x => x).ToArray();
        var bytes = new byte[hs.Length * 4]; Buffer.BlockCopy(hs, 0, bytes, 0, bytes.Length); return Convert.ToBase64String(bytes);
    }
    static bool IsNameof(SyntaxNode call, SymbolInfo info) => call is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } } && info.Symbol is null && info.CandidateSymbols.Length == 0;
    static string Hash12(IEnumerable<string> parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u0001", parts)))).ToLowerInvariant()[..12];

    public static void Run(string repoDir, string outFile)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cfg = new Config("emit", RefMode.Packs, PkgMode.Assets, GenMode.Xaml, true);
        var built = InputBuilder.BuildAll(repoDir, cfg);
        string Rel(string p) => Path.GetRelativePath(repoDir, p).Replace(Path.DirectorySeparatorChar, '/');

        var symbols = new Dictionary<string, object>(); var userIds = new HashSet<string>();
        var entries = new List<object>(); var calls = new Dictionary<(string, string, string, string), int>(); var data = new Dictionary<(string, string, string), int>();
        string? Id(ISymbol? s) => s?.OriginalDefinition.GetDocumentationCommentId();
        foreach (var b in built) foreach (var t in b.UserTrees)
        {
            var model = b.Compilation.GetSemanticModel(t);
            foreach (var n in t.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                if (model.GetDeclaredSymbol(n) is IMethodSymbol s && Id(s) is { } id) userIds.Add(id);
        }
        int unresolvedTotal = 0, callsTotal = 0; var projects = new List<object>();
        foreach (var b in built)
        {
            int c = 0, r = 0, cand = 0, un = 0; var errs = new Dictionary<string, int>();
            foreach (var d in b.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)) errs[d.Id] = errs.GetValueOrDefault(d.Id) + 1;
            foreach (var t in b.UserTrees)
            {
                var model = b.Compilation.GetSemanticModel(t); var root = t.GetRoot(); var file = Rel(t.FilePath);
                void Call(string from, SyntaxNode call, string via)
                {
                    var info = model.GetSymbolInfo(call); if (IsNameof(call, info)) return; c++;   // R-19: nameof は呼び出しではない（未解決に数えない）
                    var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                    if (info.Symbol is not null) r++; else if (syms.Length > 0) cand++; else un++;
                    foreach (var m in syms.OfType<IMethodSymbol>())
                        if (Id(m) is { } to && userIds.Contains(to) && to != from)
                        {
                            // 確実 = 1 つに解決でき、実体が決まる呼び出し。推定 = 候補が複数／仮想・抽象・インターフェースの呼び出し（実行時の実体は別）
                            var dispatch = m.IsVirtual || m.IsAbstract || m.ContainingType.TypeKind == TypeKind.Interface;
                            var cert = info.Symbol is null || dispatch ? "推定" : "確実";
                            var how = info.Symbol is null ? "ambiguous" : dispatch ? "dispatch" : via;
                            var key = (from, to, cert, how); calls[key] = calls.GetValueOrDefault(key) + 1;
                        }
                }
                foreach (var decl in root.DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                {
                    if (model.GetDeclaredSymbol(decl) is not IMethodSymbol owner || Id(owner) is not { } from) continue;
                    var span = t.GetLineSpan(decl.Span);
                    symbols[from] = new
                    {
                        symbol = from, kind = "関数", project = b.Project.Name, file, container = Id(owner.ContainingType),
                        hash = "v1:" + Hash12(decl.DescendantTokens().Select(x => x.Text)), tokens = decl.DescendantTokens().Count(), fp = Bag(decl.DescendantTokens().Select(x => x.Text)), lines = new[] { span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1 },
                    };
                    foreach (var call in decl.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)) Call(from, call, "direct");
                    foreach (var asg in decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && model.GetSymbolInfo(a.Left).Symbol is IEventSymbol))
                    {
                        var rhs = model.GetSymbolInfo(asg.Right); var h = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                        if (h is not null && Id(h) is { } to && userIds.Contains(to) && to != from) { var key = (from, to, "確実", "event"); calls[key] = calls.GetValueOrDefault(key) + 1; }
                    }
                    // データの読み書き（ユーザーのソースで宣言したフィールド・プロパティ）
                    foreach (var idn in decl.DescendantNodes().OfType<IdentifierNameSyntax>())
                    {
                        var sym = model.GetSymbolInfo(idn).Symbol;
                        if (sym is not (IFieldSymbol or IPropertySymbol) || sym.DeclaringSyntaxReferences.Length == 0 || (sym is IFieldSymbol { IsConst: true })) continue;
                        var access = idn.Parent switch
                        {
                            AssignmentExpressionSyntax a when a.Left == idn && a.IsKind(SyntaxKind.SimpleAssignmentExpression) => "write",
                            AssignmentExpressionSyntax a when a.Left == idn => "both",
                            PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.PreIncrementExpression) || p.IsKind(SyntaxKind.PreDecrementExpression) => "both",
                            PostfixUnaryExpressionSyntax => "both",
                            _ => "read",
                        };
                        var key = (from, Id(sym) ?? sym.ToDisplayString(), access); data[key] = data.GetValueOrDefault(key) + 1;
                    }
                    // 入口: static Main、フレームワークの基底の上書き（On*）
                    if (owner is { Name: "Main", IsStatic: true }) entries.Add(new { symbol = from, kind = "main", certainty = "確実", evidence = "static Main" });
                    if (owner.IsOverride && owner.Name.StartsWith("On") && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 })
                        entries.Add(new { symbol = from, kind = "その他", certainty = "確実", evidence = "override " + owner.Name });
                    // R-19: ホスティングの常駐処理（Worker・Windows サービスの BackgroundService.ExecuteAsync）は周期処理の入口
                    if (owner.IsOverride && owner.Name == "ExecuteAsync" && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 })
                        entries.Add(new { symbol = from, kind = "周期処理", certainty = "確実", evidence = "override ExecuteAsync (hosted service)" });
                }
                // トップレベルステートメント: 擬似の関数として呼び出しを拾う
                var globals = root.DescendantNodes().OfType<GlobalStatementSyntax>().ToList();
                if (globals.Count > 0)
                {
                    var from = $"M:{b.Project.Name}.<Main>$";
                    symbols[from] = new { symbol = from, kind = "関数", project = b.Project.Name, file, container = (string?)null, hash = "v1:" + Hash12(globals.SelectMany(g => g.DescendantTokens()).Select(x => x.Text)), lines = new[] { 1, 1 }, synthetic = true };
                    entries.Add(new { symbol = from, kind = "main", certainty = "確実", evidence = "top-level statements" });
                    foreach (var call in globals.SelectMany(g => g.DescendantNodes()).Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)) Call(from, call, "direct");
                }
            }
            // 生成コードの Main と、XAML のハンドラの配線（合成した __XamlWire の `+=`）
            foreach (var t in b.GeneratedTrees)
            {
                var model = b.Compilation.GetSemanticModel(t);
                foreach (var m in t.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == "Main"))
                    if (model.GetDeclaredSymbol(m) is IMethodSymbol { IsStatic: true } ms && Id(ms) is { } mid)
                    {
                        // 生成コードの記号は、台帳の anchor にできるよう、元の XAML を file にして symbols に入れる（generated: true）
                        var xaml = Path.GetFileName(t.FilePath).Replace("<xaml:", "").TrimEnd('>'); if (xaml.EndsWith(".g.cs")) xaml = xaml[..^5] + ".xaml";
                        var src = Directory.EnumerateFiles(b.Project.Dir, xaml, SearchOption.AllDirectories).FirstOrDefault(f => !InputBuilder.IsBuildDir(f));
                        symbols.TryAdd(mid, new { symbol = mid, kind = "関数", project = b.Project.Name, file = src is null ? xaml : Rel(src), container = Id(ms.ContainingType), hash = "v1:" + Hash12(m.DescendantTokens().Select(x => x.Text)), lines = new[] { 1, 1 }, generated = true });
                        entries.Add(new { symbol = mid, kind = "main", certainty = "確実", evidence = "generated Main (" + Path.GetFileName(t.FilePath) + ")" });
                    }
                foreach (var asg in t.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
                {
                    var rhs = model.GetSymbolInfo(asg.Right); var h = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                    if (h is not null && Id(h) is { } hid && userIds.Contains(hid)) entries.Add(new { symbol = hid, kind = "XAMLイベント", certainty = "確実", evidence = "xaml handler (" + Path.GetFileName(t.FilePath) + ")" });
                }
            }
            callsTotal += c; unresolvedTotal += un;
            projects.Add(new
            {
                name = b.Project.Name, tfm = b.Project.Tfm, source_files = b.UserTrees.Count,
                generated = cfg.Gen == GenMode.Real ? "obj" : b.GeneratedTrees.Any(x => x.FilePath.StartsWith("<xaml:")) ? "synthesized" : "none",
                calls = c, resolved = r, candidate_only = cand, unresolved = un, errors = errs, notes = b.Notes.Where(n => !n.StartsWith("条件付き")).Distinct().ToList(),
            });
        }
        var ratio = callsTotal == 0 ? 0 : (double)unresolvedTotal / callsTotal;
        var files = Directory.EnumerateFiles(repoDir, "*.*", SearchOption.AllDirectories).Where(f => !InputBuilder.IsBuildDir(f) && (f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith(".csproj") || f.EndsWith(".props"))).OrderBy(f => Rel(f), StringComparer.Ordinal).ToList();
        var tree = "v1:" + Hash12(files.Select(f => Rel(f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
        string? rev = null; if (Directory.Exists(Path.Combine(repoDir, ".git")))
            try { rev = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", $"-C \"{repoDir}\" rev-parse --short HEAD") { RedirectStandardOutput = true, UseShellExecute = false })!.StandardOutput.ReadToEnd().Trim(); } catch { }
        var result = new
        {
            schema = "analysis/1",
            analyzer = new { id = "csharp-roslyn", version = "0.0-spike", engine = "Roslyn " + typeof(Compilation).Assembly.GetName().Version, fingerprint = "tokenbag/1" },
            source = new { root = "app", vcs = rev is null ? "none" : "git", rev, tree },
            input = new
            {
                level = ratio < 0.01 ? "良好" : ratio < 0.05 ? "低下" : "不良", calls = callsTotal, unresolved_calls = unresolvedTotal,
                projects,
            },
            symbols = symbols.Values, entries = entries.DistinctBy(e => JsonSerializer.Serialize(e)).ToList(),
            calls = calls.Select(kv => new { from = kv.Key.Item1, to = kv.Key.Item2, certainty = kv.Key.Item3, via = kv.Key.Item4, count = kv.Value }).ToList(),
            data = data.Select(kv => new { symbol = kv.Key.Item1, target = kv.Key.Item2, access = kv.Key.Item3, certainty = "確実", count = kv.Value }).ToList(),
            branches = Array.Empty<object>(),
        };
        File.WriteAllText(outFile, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Console.WriteLine($"出力: {outFile} ({new FileInfo(outFile).Length / 1024} KB, {sw.Elapsed.TotalSeconds:0.0} 秒)");
        Console.WriteLine($"symbols {symbols.Count} / entries {result.entries.Count} / calls {calls.Count}（確実 {calls.Where(k => k.Key.Item3 == "確実").Sum(k => 1)}・推定 {calls.Where(k => k.Key.Item3 == "推定").Sum(k => 1)}） / data {data.Count} / 入力の品質 {result.input.level}（未解決 {unresolvedTotal}/{callsTotal}）");
        foreach (var g in calls.GroupBy(k => (k.Key.Item3, k.Key.Item4))) Console.WriteLine($"  calls {g.Key.Item1}/{g.Key.Item2}: {g.Count()}");
    }
}
