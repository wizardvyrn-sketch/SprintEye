// 検証プロト（使い捨て）: R-05「anchor の追跡の穴」（spec 03 §3.6.3、U-03-3）。
//   Git の履歴（非マージのコミットごとに 親 → 子）で、親にあった記号（関数・プロパティ・型）の anchor が子で
//   どうなるかを分類し、記号が見つからなくなったもの（シグネチャ変更・改名・移動）を、段階的な照合で追えるかを測る。
//   照合の正解（独立の物差し）: git diff の行の対応づけ。親の記号の行のうち変わっていない行が、子のどの記号に移ったか。
//   記号の ID は構文だけから作る近似（Roslyn のドキュメントコメント ID に近い形。意味解析なし = 参照なしで速い）。
// 使い方: dotnet run -c Release -- <gitリポジトリ(bare可)> [--detail <出力ファイル>] [--theta 0.6]
//   リポジトリは読み取りのみ。出力の詳細には記号名が入るのでリポジトリに入れない。

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length < 1) { Console.Error.WriteLine("usage: <git repo> [--detail out.json] [--theta 0.6]"); return 2; }
var repo = args[0]; string? detailOut = null; double theta = 0.6;
for (int i = 1; i < args.Length - 1; i++) { if (args[i] == "--detail") detailOut = args[i + 1]; if (args[i] == "--theta") theta = double.Parse(args[i + 1]); }

var git = new Git(repo);
var commits = git.Lines("rev-list", "--all", "--no-merges", "--parents", "--reverse").Select(l => l.Split(' ')).Where(p => p.Length == 2).Select(p => (Commit: p[0], Parent: p[1])).ToList();
Console.WriteLine($"対象: {repo}  非マージのコミット {commits.Count} 件（親が 1 つのもの）");

var blobCache = new Dictionary<string, List<Sym>>();
List<Sym> SymsOfBlob(string blob, string path)
{
    if (blobCache.TryGetValue(blob, out var c)) return c;
    var src = git.Blob(blob); var tree = CSharpSyntaxTree.ParseText(src);
    return blobCache[blob] = Extractor.Extract(tree, path);
}
Snapshot Snap(string commit)
{
    var files = git.Lines("ls-tree", "-r", "--full-tree", commit).Select(l => Regex.Match(l, @"^\d+ blob ([0-9a-f]+)\t(.+)$")).Where(m => m.Success && m.Groups[2].Value.EndsWith(".cs") && !Regex.IsMatch(m.Groups[2].Value, @"(^|/)(bin|obj)/"))
        .Select(m => (Path: m.Groups[2].Value, Blob: m.Groups[1].Value)).ToList();
    var syms = new List<Sym>(); foreach (var (p, b) in files) syms.AddRange(SymsOfBlob(b, p).Select(s => s with { File = p }));
    return new Snapshot(files.ToDictionary(f => f.Path, f => f.Blob), syms);
}

// ---- R-06: 「要確認」が出る頻度の測定（--retouch）。一度変更された関数が、その後の別のコミットでまた変わる割合 ----
//   開発アイテムが「実装済み」になった時点の anchor ハッシュを基準にすると、同じ関数がその後に変わるたびに「要確認」が出る。
//   その出る頻度・原因（コミットの種類）・変更の大きさ（トークンの類似度）を履歴で測る。出力に名前は入れない。
if (args.Contains("--retouch"))
{
    var changedAt = new Dictionary<string, List<(int Idx, string Kind, double Dice)>>();   // 関数 ID → 本体が変わったコミットの並び
    for (int ci = 0; ci < commits.Count; ci++)
    {
        var (commit, parent) = commits[ci];
        var P = Snap(parent); var C = Snap(commit);
        var kindOfCommit = Regex.Match(git.Lines("log", "-1", "--format=%s", commit).FirstOrDefault() ?? "", @"^(\w+)(\(|:|!)").Groups[1].Value;
        if (kindOfCommit == "") kindOfCommit = "other";
        var pById = new Dictionary<string, Sym>(); foreach (var s in P.Syms) pById.TryAdd(s.Id, s);
        foreach (var s in C.Syms)
            if (s.Kind != "T" && pById.TryGetValue(s.Id, out var old) && old.Hash != s.Hash)
            {
                if (!changedAt.TryGetValue(s.Id, out var l)) changedAt[s.Id] = l = new();
                if (l.Count == 0 || l[^1].Idx != ci) l.Add((ci, kindOfCommit, Matcher.Dice(old.Tokens, s.Tokens)));
            }
    }
    int first = 0, again = 0, within1 = 0, within3 = 0, within5 = 0; var causes = new Dictionary<string, int>(); int minor = 0, major = 0;
    var nth = new Dictionary<int, int>();
    foreach (var (_, l) in changedAt)
    {
        first++;
        if (l.Count >= 2) { again++; if (l[1].Idx - l[0].Idx <= 1) within1++; if (l[1].Idx - l[0].Idx <= 3) within3++; if (l[1].Idx - l[0].Idx <= 5) within5++; }
        for (int k = 1; k < l.Count; k++) { causes[l[k].Kind] = causes.GetValueOrDefault(l[k].Kind) + 1; if (l[k].Dice >= 0.9) minor++; else major++; }
        nth[Math.Min(l.Count, 6)] = nth.GetValueOrDefault(Math.Min(l.Count, 6)) + 1;
    }
    var firstKinds = new Dictionary<string, int>(); foreach (var (_, l) in changedAt) firstKinds[l[0].Kind] = firstKinds.GetValueOrDefault(l[0].Kind) + 1;
    Console.WriteLine($"本体が変わった関数（延べ）: {changedAt.Count} 個 / 変更の延べ回数 {changedAt.Sum(kv => kv.Value.Count)}");
    Console.WriteLine($"その後にもう一度変わった関数: {again}（{100.0 * again / Math.Max(1, first):F0}%）  1 コミット以内 {within1} / 3 以内 {within3} / 5 以内 {within5}");
    Console.WriteLine("変わった回数ごとの関数の数（6=6回以上）: " + string.Join("  ", nth.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}回={kv.Value}")));
    Console.WriteLine("2 回目以降の変更を起こしたコミットの種類: " + string.Join("  ", causes.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")));
    Console.WriteLine("最初の変更を起こしたコミットの種類: " + string.Join("  ", firstKinds.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key}={kv.Value}")));
    Console.WriteLine($"2 回目以降の変更の大きさ: 軽微（類似度 0.9 以上）{minor} / それ以外 {major}");
    return 0;
}

var stats = new Dictionary<string, int>(); void Inc(string k) => stats[k] = stats.GetValueOrDefault(k) + 1;
var rows = new List<object>(); var agree = new Dictionary<string, (int ok, int ng, int none)>();
foreach (var (commit, parent) in commits)
{
    var P = Snap(parent); var C = Snap(commit);
    if (!P.Syms.Any(s => true)) continue;
    var cById = new Dictionary<string, Sym>(); foreach (var s in C.Syms) cById.TryAdd(s.Id, s);
    var pIds = new HashSet<string>(P.Syms.Select(s => s.Id));
    var fresh = C.Syms.Where(s => !pIds.Contains(s.Id)).ToList();                    // 親に無かった記号（後継の候補）
    var map = LineMap.Build(git, parent, commit);                                    // 行の対応づけ（独立の物差し）
    var taken = new HashSet<string>();
    foreach (var f in P.Syms)
    {
        var kind = f.Kind == "T" ? "型" : "関数";
        if (cById.TryGetValue(f.Id, out var same)) { Inc($"{kind}/同じ記号/" + (same.Hash == f.Hash ? "変更なし" : "本体が変わった")); continue; }
        Inc($"{kind}/記号が見つからない");
        // ---- 段階的な照合 ----
        var (stage, cand, amb) = Matcher.Match(f, fresh, theta);
        Inc($"{kind}/照合/" + stage + (amb ? "(複数)" : ""));
        // ---- 独立の物差し: 行の対応 ----
        var truth = map.Successor(f, C.Syms);
        string verdict;
        if (truth is null) { verdict = "物差しなし"; }
        else if (cand is not null && cand.Id == truth.Id) verdict = "一致";
        else if (cand is null) verdict = "見失い（物差しはあり）";
        else verdict = "不一致";
        Inc($"{kind}/物差し/" + verdict);
        var a = agree.GetValueOrDefault(stage); agree[stage] = verdict == "一致" ? (a.ok + 1, a.ng, a.none) : verdict == "不一致" || verdict.StartsWith("見失い") ? (a.ok, a.ng + 1, a.none) : (a.ok, a.ng, a.none + 1);
        var bestAny = fresh.Where(s => s.Kind == f.Kind).Select(s => (s, d: Matcher.Dice(f.Tokens, s.Tokens))).OrderByDescending(x => x.d).FirstOrDefault();
        rows.Add(new { commit = commit[..7], kind, from = f.Id, file = f.File, lines = f.EndLine - f.StartLine + 1, stage, ambiguous = amb, to = cand?.Id, toFile = cand?.File, dice = cand is null ? (double?)null : Math.Round(Matcher.Dice(f.Tokens, cand.Tokens), 2), bestId = bestAny.s?.Id, bestDice = bestAny.s is null ? (double?)null : Math.Round(bestAny.d, 2), truth = truth?.Id, verdict });
    }
}

Console.WriteLine();
foreach (var g in stats.OrderBy(kv => kv.Key)) Console.WriteLine($"  {g.Key,-52} {g.Value,5}");
Console.WriteLine();
Console.WriteLine("照合の段階ごとの、独立の物差し（行の対応）との一致:  段階 / 一致 / 不一致・見失い / 物差しなし");
foreach (var (k, v) in agree.OrderBy(kv => kv.Key)) Console.WriteLine($"  {k,-34} {v.ok,5} {v.ng,8} {v.none,8}");
if (detailOut is not null) File.WriteAllText(detailOut, JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return 0;

// ================================================================
record Sym(string Id, string Kind, string Container, string Name, string Sig, string File, string Hash, string[] Tokens, int StartLine, int EndLine);
record Snapshot(Dictionary<string, string> Files, List<Sym> Syms);

static class Extractor
{
    static string H(IEnumerable<string> t) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u0001", t)))).ToLowerInvariant()[..12];
    static string Clean(string s) => Regex.Replace(s, @"\s+|global::", "");
    public static List<Sym> Extract(SyntaxTree tree, string path)
    {
        var res = new List<Sym>(); var root = tree.GetRoot();
        foreach (var n in root.DescendantNodes().Where(n => n is BaseMethodDeclarationSyntax or PropertyDeclarationSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax))
        {
            // 含む型・名前空間
            var parts = new List<string>();
            for (var p = n.Parent; p is not null; p = p.Parent)
                if (p is BaseTypeDeclarationSyntax td) parts.Add(td.Identifier.Text + (td is TypeDeclarationSyntax tds && tds.TypeParameterList is { } tp ? "`" + tp.Parameters.Count : ""));
                else if (p is BaseNamespaceDeclarationSyntax ns) parts.Add(ns.Name.ToString());
            parts.Reverse(); var container = string.Join(".", parts);
            string kind, name, sig = "";
            switch (n)
            {
                case ConstructorDeclarationSyntax c: kind = "M"; name = "#ctor"; sig = Params(c.ParameterList); break;
                case DestructorDeclarationSyntax: kind = "M"; name = "Finalize"; break;
                case MethodDeclarationSyntax m: kind = "M"; name = m.Identifier.Text + (m.TypeParameterList is { } tp2 ? "``" + tp2.Parameters.Count : "") + (m.ExplicitInterfaceSpecifier is { } ei ? "@" + Clean(ei.Name.ToString()) : ""); sig = Params(m.ParameterList); break;
                case OperatorDeclarationSyntax o: kind = "M"; name = "op_" + o.OperatorToken.Text; sig = Params(o.ParameterList); break;
                case ConversionOperatorDeclarationSyntax cv: kind = "M"; name = "op_" + cv.Type; sig = Params(cv.ParameterList); break;
                case PropertyDeclarationSyntax pr: kind = "P"; name = pr.Identifier.Text; break;
                case BaseTypeDeclarationSyntax t: kind = "T"; name = t.Identifier.Text + (t is TypeDeclarationSyntax tds2 && tds2.TypeParameterList is { } tp3 ? "`" + tp3.Parameters.Count : ""); break;
                case DelegateDeclarationSyntax d: kind = "T"; name = d.Identifier.Text; break;
                default: continue;
            }
            var id = kind == "T" ? $"T:{(container == "" ? "" : container + ".")}{name}" : $"{kind}:{container}.{name}{(kind == "M" ? "(" + sig + ")" : "")}";
            var toks = n.DescendantTokens().Select(t => t.Text).ToArray();
            var span = tree.GetLineSpan(n.Span);
            res.Add(new Sym(id, kind, container, name, sig, path, H(toks), toks, span.StartLinePosition.Line + 1, span.EndLinePosition.Line + 1));
        }
        return res;
    }
    static string Params(ParameterListSyntax pl) => string.Join(",", pl.Parameters.Select(p => (p.Modifiers.Any(m => m.IsKind(SyntaxKind.RefKeyword) || m.IsKind(SyntaxKind.OutKeyword) || m.IsKind(SyntaxKind.InKeyword)) ? p.Modifiers.First(m => m.IsKind(SyntaxKind.RefKeyword) || m.IsKind(SyntaxKind.OutKeyword) || m.IsKind(SyntaxKind.InKeyword)).Text + " " : "") + Clean(p.Type?.ToString() ?? "")));
}

static class Matcher
{
    // 段階（確実 = 人の確認なしで付け替えを提案してよい強さ／推定 = 提案はするが「推定」と明示／見失い = 候補だけ並べる）:
    //   S1 同じ型・同じ名前（シグネチャ違い）。2 つ以上なら本体が近いもの（複数）
    //   S2 内容が同じ（ハッシュ）で別の場所。短い本体は名前も同じであること
    //   S3 同じ型・ファイルで名前が近い（Async・イベントハンドラの接尾辞を除いて比べる）＋本体がある程度近い
    //   S4 別の型で名前が同じ ＋ 本体が近い（MVVM 化などの移動）
    //   S5 名前が無関係でも本体がほぼ同じ（長い本体だけ）
    public static (string Stage, Sym? Cand, bool Ambiguous) Match(Sym f, List<Sym> fresh, double theta)
    {
        var sameKind = fresh.Where(s => s.Kind == f.Kind).ToList();
        var fn = Norm(f.Name);
        var s1 = sameKind.Where(s => s.Container == f.Container && s.Name == f.Name).ToList();
        if (s1.Count == 1) return (Dice(f.Tokens, s1[0].Tokens) >= 0.3 ? "S1 同じ型・名前（確実）" : "S1 同じ型・名前（本体が大きく変わった。推定）", s1[0], false);
        if (s1.Count > 1) return ("S1 同じ型・名前（確実）", s1.OrderByDescending(s => Dice(f.Tokens, s.Tokens)).First(), true);
        var s2 = sameKind.Where(s => s.Hash == f.Hash && (f.Tokens.Length >= 15 || Norm(s.Name) == fn)).ToList();
        if (s2.Count == 1) return ("S2 内容が同じ（確実）", s2[0], false);
        if (s2.Count > 1) return ("S2 内容が同じ（確実）", s2.OrderBy(s => s.Container == f.Container ? 0 : 1).ThenByDescending(s => Norm(s.Name) == fn ? 1 : 0).First(), true);
        var s3 = sameKind.Where(s => (s.Container == f.Container || s.File == f.File) && NameClose(fn, Norm(s.Name))).Select(s => (s, d: Dice(f.Tokens, s.Tokens))).Where(x => x.d >= 0.3).OrderByDescending(x => x.d).ToList();
        if (s3.Count > 0) return ("S3 同じ型で名前が近い（推定）", s3[0].s, s3.Count > 1 && s3[1].d >= s3[0].d - 0.05);
        var s4 = sameKind.Where(s => Norm(s.Name) == fn && fn != "#ctor").Select(s => (s, d: Dice(f.Tokens, s.Tokens))).Where(x => x.d >= 0.5 && (f.Tokens.Length >= 12 || ContainerClose(f.Container, x.s.Container) || x.d >= 0.9)).OrderByDescending(x => x.d).ToList();
        if (s4.Count > 0) return ("S4 別の型で名前が同じ（推定）", s4[0].s, s4.Count > 1 && s4[1].d >= s4[0].d - 0.05);
        // S4b: 別の型で名前が近く（接尾辞だけ違うなど）、本体が近い長めの関数
        var s4b = sameKind.Where(s => NameClose(fn, Norm(s.Name)) && fn != "#ctor").Select(s => (s, d: Dice(f.Tokens, s.Tokens))).Where(x => x.d >= 0.6 && f.Tokens.Length >= 30).OrderByDescending(x => x.d).ToList();
        if (s4b.Count > 0) return ("S4 別の型で名前が近い（推定）", s4b[0].s, s4b.Count > 1 && s4b[1].d >= s4b[0].d - 0.05);
        var s5 = sameKind.Select(s => (s, d: Dice(f.Tokens, s.Tokens))).Where(x => x.d >= 0.8 && f.Tokens.Length >= 30).OrderByDescending(x => x.d).ToList();
        if (s5.Count > 0) return ("S5 名前は違うが本体がほぼ同じ（推定）", s5[0].s, s5.Count > 1 && s5[1].d >= s5[0].d - 0.05);
        return ("S6 見失い（候補だけ並べる）", null, false);
    }
    // 名前の正規化: Async の接尾辞と、イベントハンドラの接尾辞（_Click など）を除く
    public static string Norm(string n)
    {
        n = System.Text.RegularExpressions.Regex.Replace(n, "Async$", "");
        var i = n.LastIndexOf('_'); if (i > 0 && i < n.Length - 1 && !n.StartsWith("op_")) n = n[..i];
        return n.ToLowerInvariant();
    }
    static bool NameClose(string a, string b) => a == b || (a.Length >= 3 && b.Length >= 3 && (a.StartsWith(b) || b.StartsWith(a)) && (double)Math.Min(a.Length, b.Length) / Math.Max(a.Length, b.Length) >= 0.5);
    static bool ContainerClose(string a, string b) { var x = a.Split('.').Last().ToLowerInvariant(); var y = b.Split('.').Last().ToLowerInvariant(); return x.Length >= 3 && y.Length >= 3 && (x.StartsWith(y) || y.StartsWith(x)); }
    public static double Dice(string[] a, string[] b)
    {
        if (a.Length + b.Length == 0) return 0;
        var cb = new Dictionary<string, int>(); foreach (var t in b) cb[t] = cb.GetValueOrDefault(t) + 1;
        int common = 0; foreach (var t in a) if (cb.TryGetValue(t, out var c) && c > 0) { common++; cb[t] = c - 1; }
        return 2.0 * common / (a.Length + b.Length);
    }
}

// git diff の行の対応づけ: 親のファイルの行 → 子のファイルの行（変わっていない行だけ。改名したファイルも追う）
class LineMap
{
    readonly Dictionary<string, (string NewPath, List<(int OldStart, int OldCount, int NewStart, int NewCount)> Hunks)> files = new();
    public static LineMap Build(Git git, string parent, string commit)
    {
        var m = new LineMap(); string? oldP = null, newP = null;
        foreach (var l in git.Lines("diff", "-U0", "--no-color", "-M", "--no-ext-diff", parent, commit, "--", "*.cs"))
        {
            if (l.StartsWith("diff --git ")) { oldP = null; newP = null; var mm = Regex.Match(l, @"^diff --git a/(.+) b/(.+)$"); if (mm.Success) { oldP = mm.Groups[1].Value; newP = mm.Groups[2].Value; m.files[oldP] = (newP, new()); } }
            else if (l.StartsWith("@@") && oldP is not null)
            {
                var h = Regex.Match(l, @"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@");
                if (h.Success) m.files[oldP].Hunks.Add((int.Parse(h.Groups[1].Value), h.Groups[2].Success ? int.Parse(h.Groups[2].Value) : 1, int.Parse(h.Groups[3].Value), h.Groups[4].Success ? int.Parse(h.Groups[4].Value) : 1));
            }
        }
        return m;
    }
    // 親の記号の行のうち変わっていない行を子の行に写し、いちばん多く落ちた子の記号を後継とする（半分以上の行が写せたときだけ）
    public Sym? Successor(Sym f, List<Sym> childSyms)
    {
        if (!files.TryGetValue(f.File, out var info)) return null;   // 差分に出ない = ファイルは同じ（記号は同じ ID のはずで、ここには来ない）
        var mapped = new List<int>(); int total = f.EndLine - f.StartLine + 1;
        for (int ln = f.StartLine; ln <= f.EndLine; ln++)
        {
            bool removed = false; int shift = 0;
            foreach (var (os, oc, ns, nc) in info.Hunks)
            {
                if (oc == 0) { if (os < ln) shift += nc; continue; }              // 追加だけ（os は直前の行）
                if (ln >= os && ln < os + oc) { removed = true; break; }
                if (os + oc <= ln) shift += nc - oc;
            }
            if (!removed) mapped.Add(ln + shift);
        }
        if (mapped.Count * 2 < total) return null;
        var inFile = childSyms.Where(s => s.File == info.NewPath && s.Kind == f.Kind).ToList();
        var best = inFile.Select(s => (s, n: mapped.Count(x => x >= s.StartLine && x <= s.EndLine), len: s.EndLine - s.StartLine)).Where(x => x.n * 2 >= mapped.Count).OrderBy(x => x.len).FirstOrDefault();   // 入れ子は内側（短いほう）
        return best.s;
    }
}

class Git(string repo)
{
    string Run(string[] a) { var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 }; psi.ArgumentList.Add("-C"); psi.ArgumentList.Add(repo); psi.ArgumentList.Add("-c"); psi.ArgumentList.Add("core.quotepath=off"); foreach (var x in a) psi.ArgumentList.Add(x); using var p = Process.Start(psi)!; var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(); return o; }
    public IEnumerable<string> Lines(params string[] a) => Run(a).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r'));
    public string Blob(string sha) => Run(new[] { "cat-file", "-p", sha });
}
