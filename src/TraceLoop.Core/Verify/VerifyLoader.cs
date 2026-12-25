using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Verify;

/// <summary>照合の入力が揃わない理由（画面と CLI で同じ言葉にする）。</summary>
public enum VerifySetupProblem { NotConfigured, IndexMissing, IndexInvalid, NoRoot, NoAnalysis, NoSource }

public sealed class VerifySetupException(VerifySetupProblem problem, string message) : Exception(message)
{
    public VerifySetupProblem Problem { get; } = problem;
}

/// <summary>照合の入力一式: 照合の模型（索引 × 解析 × ソース）、実行の記録、root。</summary>
/// <param name="RunsConfigured">実行の記録のフォルダを指定した（無ければ「実行の記録なし」はフォルダの指定漏れでもありうる）。</param>
public sealed record VerifyInputs(VerifyModel Model, IReadOnlyDictionary<string, RunSummary> Runs, string Root, string SourceDir, bool RunsConfigured);

/// <summary>
/// 0.71A（FN-14 の段 3）: 照合の入力を読む（ソース・索引・実行の記録は読むだけ）。CLI（<c>trace verify check</c>）と画面（変更要求の「動作確認」タブ）が
/// 同じ読み方をするよう、CLI から Core に移した。台帳から読むときは <c>local.yml</c> の <c>verify.statescope</c>（index・runs・root・harness）を使う。
/// </summary>
public static partial class VerifyLoader
{
    /// <summary>関数らしい書き方（「) {」「) =>」）。解析の記号の無い C# が、関数の無いファイルか、解析の後にできたファイルかを分ける目安。</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"\)\s*(?:where\b[^{;]*)?(?:\{|=>)")] private static partial System.Text.RegularExpressions.Regex FunctionHead();

    /// <summary>台帳の設定（local.yml の verify.statescope）で入力を揃える。揃わなければ <see cref="VerifySetupException"/>。</summary>
    public static VerifyInputs FromLedger(string ledgerDir, LedgerSnapshot snap)
    {
        if (snap.Config is not { } cfg) throw new VerifySetupException(VerifySetupProblem.NoRoot, "ledger.yml を読めません（trace check で原因を確認してください）");
        var vs = snap.Local?.StateScope;
        if (vs?.Index is not { } vi) throw new VerifySetupException(VerifySetupProblem.NotConfigured, "local.yml の verify.statescope.index に StateScope の定義の索引を書いてください");
        var indexFile = Path.GetFullPath(vi, ledgerDir);
        var li = new LedgerIndex(ledgerDir);
        var root = vs.Root is { } rn ? cfg.Roots.FirstOrDefault(x => x.Name == rn) : cfg.Roots.FirstOrDefault(x => li.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault();
        if (root is null) throw new VerifySetupException(VerifySetupProblem.NoRoot, $"root が見つかりません（{vs.Root}）");
        if (li.LoadGraph(root.Name) is not { } graph) throw new VerifySetupException(VerifySetupProblem.NoAnalysis, $"root {root.Name} の解析結果がありません。先に trace scan --reverse を実行してください");
        var sourceDir = snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path is { } rp ? Path.GetFullPath(rp, ledgerDir) : null;
        if (sourceDir is null || !Directory.Exists(sourceDir)) throw new VerifySetupException(VerifySetupProblem.NoSource, $"root {root.Name} のソースのフォルダがありません（local.yml の roots で場所を書いてください）");
        var index = ReadIndex(indexFile);
        var model = Build(index, graph, LoadSource(sourceDir, graph, root.Exclude), vs.Harness is { Count: > 0 } h ? [.. h] : []);
        var runs = vs.Runs is { } vr ? VerifyEngine.ReadRuns(LoadRuns(Path.GetFullPath(vr, ledgerDir))) : new Dictionary<string, RunSummary>();
        return new VerifyInputs(model, runs, root.Name, sourceDir, vs.Runs is not null);
    }

    /// <summary>
    /// 定義の索引（statescope export --index の JSON）を読む。0.79A: フォルダを指したら StateScope の定義のフォルダとみなし、
    /// <see cref="DefsIndex"/> で索引を作る（索引の <c>tool</c> が <see cref="DefsIndex.Tool"/>、入れなかったものは <c>notes</c>。CLI はそれを出す）。
    /// </summary>
    public static JsonNode ReadIndex(string path)
    {
        if (Directory.Exists(path))
        {
            try { var r = DefsIndex.Build(path); r.Index["notes"] = new JsonArray([.. r.Notes.Select(n => (JsonNode?)n)]); return r.Index; }
            catch (DefsIndexException e) { throw new VerifySetupException(VerifySetupProblem.IndexInvalid, e.Message); }
        }
        if (!File.Exists(path)) throw new VerifySetupException(VerifySetupProblem.IndexMissing, $"定義の索引がありません（statescope export <defs> --index --out <file> で作る）: {path}");
        try { return JsonNode.Parse(File.ReadAllText(path)) ?? throw new JsonException("empty"); }
        catch (JsonException e) { throw new VerifySetupException(VerifySetupProblem.IndexInvalid, $"定義の索引を読めません: {e.Message}"); }
    }

    /// <summary>照合の模型を作る（索引の形が違えば <see cref="VerifySetupProblem.IndexInvalid"/>）。</summary>
    public static VerifyModel Build(JsonNode index, AnalysisGraph graph, VerifySource source, IReadOnlyList<string> harness)
    {
        try { return VerifyEngine.Build(index, graph, source, harness); }
        catch (FormatException e) { throw new VerifySetupException(VerifySetupProblem.IndexInvalid, e.Message); }
    }

    /// <summary>ソース（読むだけ）: 解析の記号のある .cs、root の下の .html（bin・obj・node_modules を除く）、解析の記号のファイルを含むプロジェクトの .csproj と .xaml。</summary>
    /// <param name="exclude">0.85A: root の exclude の glob（Java・Kotlin のファイルにだけ当てる。null なら当てない）。</param>
    public static VerifySource LoadSource(string root, AnalysisGraph graph, IReadOnlyList<string>? exclude = null)
    {
        var files = new Dictionary<string, string[]>(StringComparer.Ordinal);
        // 0.85A [仮案-73]: Java・Kotlin（関数の切れ目と文字列の定数だけを読む。言語の境目の推定の結び付き）。ビルドの出力・root の exclude は除く
        var ex = exclude is null ? null : new Index.GlobSet(exclude);
        foreach (var p in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
        {
            if (!(p.EndsWith(".java", StringComparison.Ordinal) || p.EndsWith(".kt", StringComparison.Ordinal))) continue;
            var rel = Rel(root, p);
            if (Skip(rel) || rel.Contains("/build/", StringComparison.Ordinal) || rel.StartsWith("build/", StringComparison.Ordinal) || rel.Contains("/.gradle/", StringComparison.Ordinal)
                || (ex is not null && ex.IsMatch(rel))) continue;
            files[rel] = Lines(p);
        }
        foreach (var f in graph.Symbols.Select(s => s.File).Distinct())
        {
            var p = Path.Combine(root, f);
            if (File.Exists(p)) files[f] = Lines(p);
        }
        foreach (var p in Directory.EnumerateFiles(root, "*.html", SearchOption.AllDirectories))
        {
            var rel = Rel(root, p);
            if (!Skip(rel)) files[rel] = Lines(p);
        }
        // 0.79A: 画面の TypeScript / TSX（試験・型の宣言・ビルドの出力は除く）
        foreach (var p in Directory.EnumerateFiles(root, "*.ts*", SearchOption.AllDirectories))
        {
            var rel = Rel(root, p);
            if (!(rel.EndsWith(".ts", StringComparison.Ordinal) || rel.EndsWith(".tsx", StringComparison.Ordinal)) || Skip(rel) || rel.EndsWith(".d.ts", StringComparison.Ordinal)
                || rel.Contains(".test.", StringComparison.Ordinal) || rel.Contains("/test/", StringComparison.Ordinal) || rel.Contains("/dist/", StringComparison.Ordinal)) continue;
            files[rel] = Lines(p);
        }
        // 0.68A: プロジェクトはどの深さでも（解析の記号のファイルを含むものだけ。試作・bin・obj は入らない）。XAML は要素の名前の結び付きに使う
        var csFiles = graph.Symbols.Select(x => x.File).Distinct().ToList();
        var csproj = new Dictionary<string, string>(StringComparer.Ordinal);
        var functionless = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in Directory.EnumerateFiles(root, "*.csproj", SearchOption.AllDirectories))
        {
            var rel = Rel(root, p);
            var dir = rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";
            if (Skip(rel) || !csFiles.Any(f => f.StartsWith(dir + "/", StringComparison.Ordinal))) continue;
            csproj[rel] = File.ReadAllText(p);
            foreach (var x in Directory.EnumerateFiles(Path.GetDirectoryName(p)!, "*.cs", SearchOption.AllDirectories))
            {
                var cr = Rel(root, x);
                if (!files.ContainsKey(cr) && !Skip(cr) && !FunctionHead().IsMatch(File.ReadAllText(x))) functionless.Add(cr);
            }
            foreach (var x in Directory.EnumerateFiles(Path.GetDirectoryName(p)!, "*.xaml", SearchOption.AllDirectories))
            {
                var xr = Rel(root, x);
                if (!Skip(xr)) files[xr] = Lines(x);
            }
        }
        return new VerifySource(files, csproj, functionless);
    }

    /// <summary>実行の記録のフォルダ（runs/）: 実行ごとのフォルダの verdicts.json と coverage.json（値は読まない）。</summary>
    public static IEnumerable<(string Run, string Verdicts, string? Coverage)> LoadRuns(string dir)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var d in Directory.EnumerateDirectories(dir).Order(StringComparer.Ordinal))
        {
            var v = Path.Combine(d, "verdicts.json");
            if (!File.Exists(v)) continue;
            var cov = Path.Combine(d, "coverage.json");
            yield return (Path.GetFileName(d), File.ReadAllText(v), File.Exists(cov) ? File.ReadAllText(cov) : null);
        }
    }

    /// <summary>部品の表示名（名前だけ。同じ名前が並ぶとき — html の script など — はファイル名を添える）。</summary>
    public static List<string> UnitNames(IReadOnlyList<string> ids)
    {
        var names = ids.Select(u => (File: u[..Math.Max(u.IndexOf('|'), 0)], Name: u[(u.IndexOf('|') + 1)..])).ToList();
        var dup = names.GroupBy(n => n.Name).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        return [.. names.Select(n => dup.Contains(n.Name) ? $"{Path.GetFileName(n.File)}|{n.Name}" : n.Name)];
    }

    /// <summary>流すシナリオを StateScope に貼れる形に（無ければ null）。</summary>
    public static string? RunCommand(IEnumerable<string> plan)
    {
        var p = plan.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return p.Count > 0 ? $"statescope run <defs> --scenario {string.Join(",", p)}" : null;
    }

    static string[] Lines(string p) => File.ReadAllText(p).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
    static string Rel(string root, string p) => Path.GetRelativePath(root, p).Replace('\\', '/');
    static bool Skip(string rel) => rel.StartsWith("bin/") || rel.StartsWith("obj/") || rel.Contains("/bin/") || rel.Contains("/obj/") || rel.Contains("node_modules/")
        || rel.Split('/')[..^1].Any(Index.RootScanner.IsVendorDir);   // 0.90A: Python の仮想環境など、取り込んだ部品のソース
}
