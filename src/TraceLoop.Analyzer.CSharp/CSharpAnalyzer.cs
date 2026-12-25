using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using TraceLoop.Core.Analysis;

namespace TraceLoop.Analyzers.CSharp;

/// <summary>
/// C# の解析部品（spec 02 §2.5）。入力を再現して組んだ Compilation から、記号・入口・呼び出し・データの読み書き・分岐・入力の診断を <c>analysis/1</c> で返す。
/// 確実／推定の規則: 1 つに解決でき実体が決まるものは確実。候補が複数、仮想・抽象・インターフェース経由は推定。
/// </summary>
public static class CSharpAnalyzer
{
    public const string Id = "csharp-roslyn";
    /// <summary>出力の意味が変わったら上げる（台帳の analysis_runs.analyzer.version に写る）。</summary>
    public const string Version = "1.3.0";
    public const string Fingerprint = "tokenbag/1";

    // ---- 小さな部品 ----

    /// <summary>本体の指紋（tokenbag/1）: トークンの文字列を 32 ビットのハッシュ（FNV-1a）にして並べ替えた多重集合。2 つの指紋から Dice 係数を求められる（anchor の追跡）。</summary>
    static string Bag(IEnumerable<string> toks)
    {
        var hs = toks.Select(t => { uint h = 2166136261; foreach (var b in Encoding.UTF8.GetBytes(t)) { h ^= b; h *= 16777619; } return h; }).OrderBy(x => x).ToArray();
        var bytes = new byte[hs.Length * 4];
        Buffer.BlockCopy(hs, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    static string Hash12(IEnumerable<string> parts) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u0001", parts)))).ToLowerInvariant()[..12];

    /// <summary>nameof は呼び出しではない（未解決に数えない）。</summary>
    static bool IsNameof(SyntaxNode call, SymbolInfo info) =>
        call is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.Text: "nameof" } } && info.Symbol is null && info.CandidateSymbols.Length == 0;

    static string? Id_(ISymbol? s) => s?.OriginalDefinition.GetDocumentationCommentId();

    // ---- 分岐（spec 04 §4.2 手順 6。関数ごとに全部出す。関数単位に出すか分岐単位に展開するかは出す側が決める）----

    static string Norm(string s)
    {
        var t = Regex.Replace(s, @"\s+", " ").Trim();
        return t.Length > 120 ? t[..120] + "…" : t;
    }

    static IEnumerable<AnalysisBranch> BranchesOf(string symbol, SyntaxNode decl)
    {
        foreach (var n in decl.DescendantNodes())
        {
            (string Kind, string Locator)? b = n switch
            {
                IfStatementSyntax i => ("if", $"if ({i.Condition})"),
                SwitchSectionSyntax s => ("switch", "case " + string.Join(", ", s.Labels.Select(l => l is CaseSwitchLabelSyntax c ? c.Value.ToString() : l is CasePatternSwitchLabelSyntax p ? p.Pattern.ToString() : "default"))),
                SwitchExpressionArmSyntax a => ("switch", $"{a.Pattern} =>"),
                WhileStatementSyntax w => ("loop", $"while ({w.Condition})"),
                ForStatementSyntax f => ("loop", $"for ({f.Condition})"),
                ForEachStatementSyntax fe => ("loop", $"foreach ({fe.Type} {fe.Identifier.Text} in {fe.Expression})"),
                DoStatementSyntax d => ("loop", $"do while ({d.Condition})"),
                CatchClauseSyntax c => ("catch", $"catch ({c.Declaration?.Type.ToString() ?? ""})"),
                ConditionalExpressionSyntax t => ("ternary", $"{t.Condition} ?"),
                BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } q => ("other", $"{q.Left} ??"),
                _ => null,
            };
            if (b is { } x) yield return new AnalysisBranch(symbol, x.Kind, Norm(x.Locator));
        }
    }

    // ---- 構成管理の版 ----

    static string? Git(string dir, string args)
    {
        try
        {
            var psi = new ProcessStartInfo("git", $"-C \"{dir}\" {args}") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var o = p.StandardOutput.ReadToEnd().Trim();
            p.StandardError.ReadToEnd();
            return p.WaitForExit(15000) && p.ExitCode == 0 ? o : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return null; }
    }

    // ---- ソースの版 ----

    /// <summary>解析したファイル群のハッシュ（相対パスと内容。同じ値なら同じソース）。解析より桁違いに軽いので、「前回と同じなら解析を飛ばす」判定に使う。</summary>
    public static string SourceTree(string dir, IEnumerable<string> exclude) => SourceTree(new SourceScope(dir, exclude));

    static string SourceTree(SourceScope scope)
    {
        var files = Directory.EnumerateFiles(scope.Dir, "*.*", SearchOption.AllDirectories)
            .Where(f => !scope.IsExcluded(f) && (f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith(".csproj") || f.EndsWith(".props")))
            .OrderBy(f => scope.Rel(f), StringComparer.Ordinal).ToList();
        return "v1:" + Hash12(files.Select(f => scope.Rel(f) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));
    }

    // ---- 解析 ----

    /// <param name="rootName">台帳の root 名。</param>
    /// <param name="scm">構成管理の種類（git・svn・none）。git のときだけ版（rev・dirty）を調べる。</param>
    public static AnalysisResult Analyze(string rootName, string dir, IEnumerable<string> exclude, string scm = "none")
    {
        var scope = new SourceScope(dir, exclude);
        var built = InputBuilder.BuildAll(scope);

        var symbols = new Dictionary<string, AnalysisSymbol>(); var userIds = new HashSet<string>();
        var entries = new List<AnalysisEntry>(); var calls = new Dictionary<(string, string, string, string), int>();
        var data = new Dictionary<(string, string, string), int>(); var branches = new List<AnalysisBranch>();

        foreach (var b in built)
            foreach (var t in b.UserTrees.Concat(b.BranchTrees))
            {
                var model = b.Compilation.GetSemanticModel(t);
                foreach (var n in t.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                    if (model.GetDeclaredSymbol(n) is IMethodSymbol s && Id_(s) is { } id) userIds.Add(id);
            }

        var auxCalls = new HashSet<(string, string, string, string)>(); var auxData = new HashSet<(string, string, string)>();
        int unresolvedTotal = 0, callsTotal = 0;
        var projects = new List<ProjectDiag>();
        foreach (var b in built)
        {
            int c = 0, r = 0, cand = 0, un = 0;
            var errs = new Dictionary<string, int>();
            foreach (var d in b.Compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)) errs[d.Id] = errs.GetValueOrDefault(d.Id) + 1;
            // 0.91A [仮案-83]: aux = 主の TFM で読んだファイルの、#if の別の側。無い関数・呼び出し・読み書きだけを足す（件数・質・既にある関数の指紋は変えない）
            foreach (var (t, aux) in b.UserTrees.Select(x => (x, false)).Concat(b.BranchTrees.Select(x => (x, true))))
            {
                var model = b.Compilation.GetSemanticModel(t);
                var root = t.GetRoot();
                var file = scope.Rel(t.FilePath);

                void Call(string from, SyntaxNode call, string via)
                {
                    var info = model.GetSymbolInfo(call);
                    if (IsNameof(call, info)) return;
                    if (aux && info.Symbol is null) return;   // 足すのは 1 つに解決できた呼び出しだけ
                    if (!aux) c++;
                    var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                    if (aux) { } else if (info.Symbol is not null) r++; else if (syms.Length > 0) cand++; else un++;
                    foreach (var m in syms.OfType<IMethodSymbol>())
                        if (Id_(m) is { } to && userIds.Contains(to) && to != from)
                        {
                            // 確実 = 1 つに解決でき、実体が決まる呼び出し。推定 = 候補が複数／仮想・抽象・インターフェースの呼び出し（実行時の実体は別）
                            var dispatch = m.IsVirtual || m.IsAbstract || m.ContainingType.TypeKind == TypeKind.Interface;
                            var cert = info.Symbol is null || dispatch ? "推定" : "確実";
                            var how = info.Symbol is null ? "ambiguous" : dispatch ? "dispatch" : via;
                            var key = (from, to, cert, how);
                            if (aux) auxCalls.Add(key); else calls[key] = calls.GetValueOrDefault(key) + 1;
                        }
                }

                foreach (var decl in root.DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
                {
                    if (model.GetDeclaredSymbol(decl) is not IMethodSymbol owner || Id_(owner) is not { } from) continue;
                    var span = t.GetLineSpan(decl.Span);
                    var toks = decl.DescendantTokens().Select(x => x.Text).ToList();
                    var ownType = Id_(owner.ContainingType);
                    // 洗い出しの素材: 本体の語（小文字・重複なし）、コメント、参照する型、配線の規則
                    var terms = string.Join(' ', toks.Where(x => x.Any(ch => char.IsLetterOrDigit(ch) || ch == '_')).Select(x => x.ToLowerInvariant()).Distinct());
                    var comment = string.Join(' ', decl.DescendantTrivia().Where(x => x.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia).Select(x => x.ToString())).ToLowerInvariant();
                    var types = new SortedSet<string>(StringComparer.Ordinal);
                    foreach (var idn in decl.DescendantNodes().OfType<IdentifierNameSyntax>())
                        if (model.GetSymbolInfo(idn).Symbol is INamedTypeSymbol { DeclaringSyntaxReferences.Length: > 0 } nt && Id_(nt) is { } tid && tid != ownType) types.Add(tid);
                    var subs = decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Count(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && model.GetSymbolInfo(a.Left).Symbol is IEventSymbol);
                    var wire = (owner.IsOverride && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 } or null && (owner.Name.StartsWith("On") || owner.Name == "ExecuteAsync")) || owner.Name == "Main" || subs >= 3;
                    var known = aux && symbols.TryGetValue(from, out var had) ? had : null;
                    if (known is not null)
                        symbols[from] = known with
                        {
                            Terms = string.Join(' ', (known.Terms ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Union(terms.Split(' ', StringSplitOptions.RemoveEmptyEntries))),
                            Types = (known.Types ?? []).Union(types).Order(StringComparer.Ordinal).ToArray() is { Length: > 0 } ty ? [.. ty] : null,
                            Wire = known.Wire ?? (wire ? true : null),
                        };
                    else symbols[from] = new AnalysisSymbol(from, "関数", b.Project.Name, file, ownType, "v1:" + Hash12(toks), toks.Count, Bag(toks),
                        [span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1],
                        Terms: terms, Comment: comment.Length > 0 ? comment : null, Types: types.Count > 0 ? [.. types] : null, Wire: wire ? true : null);
                    foreach (var call in decl.DescendantNodes().Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)) Call(from, call, "direct");
                    foreach (var asg in decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && model.GetSymbolInfo(a.Left).Symbol is IEventSymbol))
                    {
                        var rhs = model.GetSymbolInfo(asg.Right);
                        var h = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                        if (h is not null && Id_(h) is { } to && userIds.Contains(to) && to != from) { var key = (from, to, "確実", "event"); if (aux) auxCalls.Add(key); else calls[key] = calls.GetValueOrDefault(key) + 1; }
                    }
                    // データの読み書き（ユーザーのソースで宣言したフィールド・プロパティ）
                    foreach (var idn in decl.DescendantNodes().OfType<IdentifierNameSyntax>())
                    {
                        var sym = model.GetSymbolInfo(idn).Symbol;
                        if (sym is not (IFieldSymbol or IPropertySymbol) || sym.DeclaringSyntaxReferences.Length == 0 || sym is IFieldSymbol { IsConst: true }) continue;
                        var access = idn.Parent switch
                        {
                            AssignmentExpressionSyntax a when a.Left == idn && a.IsKind(SyntaxKind.SimpleAssignmentExpression) => "write",
                            AssignmentExpressionSyntax a when a.Left == idn => "both",
                            PrefixUnaryExpressionSyntax p when p.IsKind(SyntaxKind.PreIncrementExpression) || p.IsKind(SyntaxKind.PreDecrementExpression) => "both",
                            PostfixUnaryExpressionSyntax => "both",
                            _ => "read",
                        };
                        var key = (from, Id_(sym) ?? sym.ToDisplayString(), access);
                        if (aux) auxData.Add(key); else data[key] = data.GetValueOrDefault(key) + 1;
                    }
                    if (known is null) branches.AddRange(BranchesOf(from, decl));
                    // 入口: static Main、フレームワークの基底の上書き（On*）、ホスティングの常駐処理（ExecuteAsync）
                    if (owner is { Name: "Main", IsStatic: true }) entries.Add(new AnalysisEntry(from, "main", "確実", "static Main"));
                    if (owner.IsOverride && owner.Name.StartsWith("On") && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 })
                        entries.Add(new AnalysisEntry(from, "その他", "確実", "override " + owner.Name));
                    if (owner.IsOverride && owner.Name == "ExecuteAsync" && owner.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 })
                        entries.Add(new AnalysisEntry(from, "周期処理", "確実", "override ExecuteAsync (hosted service)"));
                }

                // トップレベルステートメント: 擬似の関数として呼び出しを拾う
                var globals = root.DescendantNodes().OfType<GlobalStatementSyntax>().ToList();
                if (globals.Count > 0)
                {
                    var from = $"M:{b.Project.Name}.<Main>$";
                    if (!aux || !symbols.ContainsKey(from)) symbols[from] = new AnalysisSymbol(from, "関数", b.Project.Name, file, null, "v1:" + Hash12(globals.SelectMany(g => g.DescendantTokens()).Select(x => x.Text)), null, null, [1, 1], Synthetic: true);
                    entries.Add(new AnalysisEntry(from, "main", "確実", "top-level statements"));
                    foreach (var call in globals.SelectMany(g => g.DescendantNodes()).Where(n => n is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax)) Call(from, call, "direct");
                }
            }

            // 生成コードの Main と、XAML のハンドラの配線（合成した __XamlWire の `+=`）
            foreach (var t in b.GeneratedTrees)
            {
                var model = b.Compilation.GetSemanticModel(t);
                foreach (var m in t.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Where(m => m.Identifier.Text == "Main"))
                    if (model.GetDeclaredSymbol(m) is IMethodSymbol { IsStatic: true } ms && Id_(ms) is { } mid)
                    {
                        // 生成コードの記号は、台帳の anchor にできるよう、元の XAML を file にして symbols に入れる（generated: true）
                        var xaml = Path.GetFileName(t.FilePath).Replace("<xaml:", "").TrimEnd('>');
                        if (xaml.EndsWith(".g.cs")) xaml = xaml[..^5] + ".xaml";
                        var src = Directory.EnumerateFiles(b.Project.Dir, xaml, SearchOption.AllDirectories).Where(f => !scope.IsExcluded(f)).OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
                        var toks = m.DescendantTokens().Select(x => x.Text);
                        symbols.TryAdd(mid, new AnalysisSymbol(mid, "関数", b.Project.Name, src is null ? xaml : scope.Rel(src), Id_(ms.ContainingType), "v1:" + Hash12(toks), null, null, [1, 1], Generated: true));
                        entries.Add(new AnalysisEntry(mid, "main", "確実", "generated Main (" + Path.GetFileName(t.FilePath) + ")"));
                    }
                foreach (var asg in t.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
                {
                    var rhs = model.GetSymbolInfo(asg.Right);
                    var h = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                    if (h is not null && Id_(h) is { } hid && userIds.Contains(hid)) entries.Add(new AnalysisEntry(hid, "XAMLイベント", "確実", "xaml handler (" + Path.GetFileName(t.FilePath) + ")"));
                }
            }

            callsTotal += c; unresolvedTotal += un;
            projects.Add(new ProjectDiag(b.Project.Name, b.Project.Tfm, b.UserTrees.Count,
                b.GeneratedTrees.Any(x => x.FilePath.StartsWith("<xaml:")) ? "synthesized" : "none",
                c, r, cand, un, errs, b.Notes.Distinct().ToList()));
        }

        foreach (var key in auxCalls) calls.TryAdd(key, 1);
        foreach (var key in auxData) data.TryAdd(key, 1);

        var tree = SourceTree(scope);
        string? rev = null; bool? dirty = null;
        if (scm == "git")
        {
            rev = Git(scope.Dir, "rev-parse --short HEAD");
            if (rev is not null) dirty = !string.IsNullOrEmpty(Git(scope.Dir, "status --porcelain"));
        }

        return new AnalysisResult(
            new AnalysisAnalyzer(Id, Version, "Roslyn " + typeof(Compilation).Assembly.GetName().Version, Fingerprint),
            new AnalysisSource(rootName, rev is null ? "none" : "git", rev, tree, dirty),
            new AnalysisInput(AnalysisResult.LevelOf(callsTotal, unresolvedTotal), callsTotal, unresolvedTotal, projects),
            [.. symbols.Values], [.. entries.DistinctBy(e => (e.Symbol, e.Kind, e.Evidence))],
            [.. calls.Select(kv => new AnalysisCall(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, kv.Key.Item4, kv.Value))],
            [.. data.Select(kv => new AnalysisData(kv.Key.Item1, kv.Key.Item2, kv.Key.Item3, "確実", kv.Value))],
            branches);
    }
}
