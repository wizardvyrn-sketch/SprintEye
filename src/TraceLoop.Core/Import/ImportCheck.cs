using System.Text.RegularExpressions;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Import;

/// <summary>取り込みファイルの検査の環境。台帳がなくても検査できる（<see cref="Snap"/> が null。別の PC・アカウントで、ファイルを作った側が確かめる使い方）。</summary>
public sealed class ImportEnv
{
    public LedgerSnapshot? Snap { get; init; }
    /// <summary>台帳の root（名前 → 設定）。空なら root の名前は確かめない。</summary>
    public IReadOnlyDictionary<string, RootConfig> Roots { get; init; } = new Dictionary<string, RootConfig>();
    /// <summary>root の名前 → ソースの場所（local.yml か <c>--source</c>）。届かない root はソースとの照合を飛ばす。</summary>
    public IReadOnlyDictionary<string, string> RootPaths { get; init; } = new Dictionary<string, string>();

    public static ImportEnv ForLedger(LedgerSnapshot snap, IReadOnlyDictionary<string, string>? extraPaths = null)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        if (snap.Local is { } l) foreach (var (k, v) in l.Roots) paths[k] = v;
        if (extraPaths is not null) foreach (var (k, v) in extraPaths) paths[k] = v;
        return new ImportEnv { Snap = snap, Roots = snap.Config?.Roots.ToDictionary(r => r.Name, StringComparer.Ordinal) ?? [], RootPaths = paths };
    }
}

/// <summary>
/// 取り込みファイルの意味の検査（spec 04 §4.7）。形（YAML の項目）は <see cref="ImportPackageReader"/> が見る。ここでは、参照の食い違い・状態の規則・
/// ソースの場所との照合（ファイルの有無・記号名・機能に結び付いていないファイル）・秘密情報らしい文字列を調べる。結果は <see cref="Diag"/>（ファイル名は取り込みファイル）。
/// 台帳・ソースは読むだけ。メッセージにはパス・キー・件数を入れるが、記録の本文や見つかった値は入れない。
/// </summary>
public static class ImportCheck
{
    public const int LongSummary = 200;
    static readonly HashSet<ItemStatus> ItemStatuses = [ItemStatus.NotStarted, ItemStatus.Implemented, ItemStatus.Tested, ItemStatus.OutOfScope, ItemStatus.Verified];
    static readonly HashSet<CrStatus> CrStatuses = [CrStatus.Filed, CrStatus.Screening, CrStatus.InProgress, CrStatus.Done];

    static readonly Regex[] Secrets =
    [
        new(@"(?i)\b(password|passwd|pwd|secret|api[_-]?key|access[_-]?key|token)\b\s*[:=]\s*[""']?[^\s""';,]{4,}", RegexOptions.Compiled),
        new(@"(?i)(AccountKey|SharedAccessKey|Password|Pwd)\s*=\s*[^;\s]{4,}", RegexOptions.Compiled),
        new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled),
        new(@"\b(AKIA[0-9A-Z]{16}|ghp_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{20,})\b", RegexOptions.Compiled),
    ];

    static readonly string[] SkippedDirs = [".git", ".svn", ".hg", "bin", "obj", "node_modules", "packages", ".vs", "TestResults"];

    public static List<Diag> Run(ImportPackage pkg, string fileName, ImportEnv env)
    {
        var d = new List<Diag>();
        void Add(Severity s, string code, string path, int line, string msg) => d.Add(new Diag(s, code, fileName, path, line, msg));
        var snap = env.Snap;

        // ---- root ----
        if (env.Roots.Count > 0 && !env.Roots.ContainsKey(pkg.Root))
            Add(Severity.Error, "E_REF", "root", 0, $"root '{pkg.Root}' が台帳にありません（使える root: {string.Join("・", env.Roots.Keys)}）");
        env.RootPaths.TryGetValue(pkg.Root, out var rootPath);
        var reachable = rootPath is not null && Directory.Exists(rootPath);
        if (rootPath is not null && !reachable) Add(Severity.Warning, "W_IMPORT_SOURCE", "root", 0, $"root '{pkg.Root}' のソースの場所に届きません。ファイル・記号名の照合は飛ばします");
        if (rootPath is null) Add(Severity.Info, "I_IMPORT_SOURCE", "root", 0, $"root '{pkg.Root}' のソースの場所が分からないため、ファイル・記号名の照合は飛ばします（台帳の local.yml か --source {pkg.Root}=<フォルダ> で指定できます）");

        // ---- キーの一意 ----
        var fKeys = Dups(pkg.Features.Select(f => (f.Key, f.Line)), "features", Add);
        var qKeys = Dups(pkg.Questions.Select(q => (q.Key, q.Line)), "questions", Add);
        Dups(pkg.Changes.Select(c => (c.Key, c.Line)), "changes", Add);
        var itemKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int ci = 0; ci < pkg.Changes.Count; ci++)
            for (int ii = 0; ii < pkg.Changes[ci].Items.Count; ii++)
            {
                var it = pkg.Changes[ci].Items[ii];
                if (!itemKeys.Add(it.Key)) Add(Severity.Error, "E_RULE", $"changes[{ci}].items[{ii}].key", it.Line, $"アイテムの key '{it.Key}' がほかのアイテムと重なっています（key はファイル全体で 1 つにしてください）");
            }

        // 参照できるのは、このファイルの key・台帳の ID・以前の取り込みで台帳に入った key（ファイルを分けたとき）
        bool KnownFeature(string r) => fKeys.Contains(r) || (Ids.F.IsMatch(r) && (snap is null || snap.Features.ContainsKey(r))) || (snap is not null && snap.Features.Values.Any(f => f.ImportKey == r));
        bool KnownQuestion(string r) => qKeys.Contains(r) || (Ids.Q.IsMatch(r) && (snap is null || snap.Discussions.ContainsKey(r))) || (snap is not null && snap.Discussions.Values.Any(q => q.ImportKey == r));

        // ---- 機能 ----
        for (int i = 0; i < pkg.Features.Count; i++)
        {
            var f = pkg.Features[i];
            var p = $"features[{i}]";
            if (f.Files.Count == 0) Add(Severity.Warning, "W_IMPORT_EMPTY", p, f.Line, $"機能 '{f.Key}' に files がありません（どのファイルの機能か分からず、点検・影響の洗い出しに使えません）");
            foreach (var file in f.Files) Probe(file, p + ".files", f.Line);
            foreach (var file in f.Exclude) Probe(file, p + ".exclude", f.Line);
            foreach (var doc in f.Docs) Probe(doc.File, p + ".docs", f.Line);
            Secret(p, f.Line, f.Name, f.Summary, f.Notes);
            Long(p + ".summary", f.Line, f.Summary);
        }

        // ---- 協議 ----
        for (int i = 0; i < pkg.Questions.Count; i++)
        {
            var q = pkg.Questions[i];
            var p = $"questions[{i}]";
            foreach (var r in q.Features) if (!KnownFeature(r)) Add(Severity.Error, "E_REF", p + ".features", q.Line, $"協議 '{q.Key}' の機能 '{r}' が見つかりません（このファイルの機能の key か、台帳の機能 ID）");
            Secret(p, q.Line, q.Title, q.Question, q.Notes);
        }

        // ---- 変更要求・アイテム ----
        for (int ci = 0; ci < pkg.Changes.Count; ci++)
        {
            var c = pkg.Changes[ci];
            var cp = $"changes[{ci}]";
            if (c.Status is { } cs && !CrStatuses.Contains(cs))
                Add(Severity.Error, "E_RULE", cp + ".status", c.Line, $"変更要求の状態は 起票・洗い出し中・対応中・完了 のどれかにしてください（{Jp.Name(cs)}。中止は取り込み後に台帳で閉じます）");
            foreach (var r in c.Features) if (!KnownFeature(r)) Add(Severity.Error, "E_REF", cp + ".features", c.Line, $"変更要求 '{c.Key}' の機能 '{r}' が見つかりません（このファイルの機能の key か、台帳の機能 ID）");
            foreach (var r in c.Questions) if (!KnownQuestion(r)) Add(Severity.Error, "E_REF", cp + ".questions", c.Line, $"変更要求 '{c.Key}' の協議 '{r}' が見つかりません（このファイルの協議の key か、台帳の協議 ID）");
            if (c.Items.Count == 0) Add(Severity.Warning, "W_IMPORT_EMPTY", cp, c.Line, $"変更要求 '{c.Key}' にアイテム（影響個所・作業）がありません");
            Secret(cp, c.Line, c.Title, c.Background, c.Notes);
            Long(cp + ".title", c.Line, c.Title, 100);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int ii = 0; ii < c.Items.Count; ii++)
            {
                var it = c.Items[ii];
                var ip = $"{cp}.items[{ii}]";
                if (!ItemStatuses.Contains(it.Status) || it.Status == ItemStatus.Verified && !it.Cleaned)
                    Add(Severity.Error, "E_RULE", ip + ".status", it.Line, $"アイテムの状態は 未着手・実装済み・テスト済み・整理済み・対象外 のどれかにしてください（{Jp.Name(it.Status)}。協議待ちは取り込み後に台帳で付けます。確認した記録のある「確認済み」は取り込めません。動作を確認していない完了は「整理済み」と書きます）");
                if (it.Status == ItemStatus.OutOfScope && string.IsNullOrWhiteSpace(it.Reason))
                    Add(Severity.Error, "E_RULE", ip + ".reason", it.Line, "状態が「対象外」のときは reason（理由）が必要です");
                if (it.Feature is { } fr && !KnownFeature(fr))
                    Add(Severity.Error, "E_REF", ip + ".feature", it.Line, $"アイテム '{it.Key}' の機能 '{fr}' が見つかりません（このファイルの機能の key か、台帳の機能 ID）");
                if (it.Target?.Root is { } tr && env.Roots.Count > 0 && !env.Roots.ContainsKey(tr))
                    Add(Severity.Error, "E_REF", ip + ".target.root", it.Line, $"アイテム '{it.Key}' の root '{tr}' が台帳にありません");
                if (it.Target is null && it.Kind is ItemKind.Change or ItemKind.Impact && it.Document is null)
                    Add(Severity.Warning, "W_IMPORT_EMPTY", ip, it.Line, $"アイテム '{it.Key}'（{Jp.Name(it.Kind)}）に target（影響個所のファイル）がありません");
                if (it.Kind == ItemKind.DocUpdate && it.Document is null)
                    Add(Severity.Warning, "W_IMPORT_EMPTY", ip, it.Line, $"アイテム '{it.Key}'（文書更新）に document がありません");
                if (it.Target is { } t)
                {
                    Probe(t.File, ip + ".target.file", it.Line, t.Root);
                    if (t.Hint is { } h) ProbeHint(t.File, h, ip + ".target.hint", it.Line, t.Root);
                    if (!seen.Add($"{t.File}|{t.Hint}")) Add(Severity.Warning, "W_IMPORT_DUP", ip, it.Line, $"同じ変更要求 '{c.Key}' に、同じ影響個所（{t.File}）のアイテムが重なっています");
                }
                if (it.Document is { } doc) Probe(doc.File, ip + ".document.file", it.Line);
                Secret(ip, it.Line, it.Summary, it.Reason, it.Notes, it.Target?.Hint);
                Long(ip + ".summary", it.Line, it.Summary);
            }
        }

        if (reachable) Coverage(pkg, env, rootPath!, d, fileName);
        return d;

        // ------------------------------------------------------------------
        HashSet<string> Dups(IEnumerable<(string Key, int Line)> keys, string path, Action<Severity, string, string, int, string> add)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (k, line) in keys)
                if (!set.Add(k)) add(Severity.Error, "E_RULE", path, line, $"key '{k}' が重なっています（{path} の中で 1 つにしてください）");
            return set;
        }

        void Probe(string rel, string path, int line, string? root = null)
        {
            var rp = root ?? pkg.Root;
            if (!env.RootPaths.TryGetValue(rp, out var basePath) || !Directory.Exists(basePath)) return;
            var full = Path.Combine(basePath, rel.TrimEnd('/'));
            var ok = rel.EndsWith('/') ? Directory.Exists(full) : File.Exists(full) || Directory.Exists(full);
            if (!ok) Add(Severity.Warning, "W_IMPORT_PATH", path, line, $"root '{rp}' に '{rel}' が見つかりません（パスの誤り・root の指定違いの疑い）");
        }

        void ProbeHint(string rel, string hint, string path, int line, string? root)
        {
            var rp = root ?? pkg.Root;
            if (rel.EndsWith('/') || !env.RootPaths.TryGetValue(rp, out var basePath) || !Directory.Exists(basePath)) return;
            var ident = HintIdentifier(hint);
            if (ident is null) return;
            var full = Path.Combine(basePath, rel);
            if (!File.Exists(full)) return;
            var text = ReadText(full);
            if (text is not null && !Regex.IsMatch(text, $@"\b{Regex.Escape(ident)}\b"))
                Add(Severity.Warning, "W_IMPORT_HINT", path, line, $"'{rel}' に記号名 '{ident}' が見つかりません（名前の誤り・別のファイルの疑い）");
        }

        void Secret(string path, int line, params string?[] texts)
        {
            foreach (var t in texts)
                if (t is not null && Secrets.Any(rx => rx.IsMatch(t)))
                { Add(Severity.Warning, "W_IMPORT_SECRET", path, line, "パスワード・鍵・トークンらしい文字列があります。台帳に入れる前に取り除いてください（値はここには出しません）"); return; }
        }

        void Long(string path, int line, string? text, int max = LongSummary)
        {
            if (text is not null && text.Length > max) Add(Severity.Warning, "W_IMPORT_LONG", path, line, $"長すぎます（{text.Length} 文字。{max} 文字までの 1 行にまとめてください。詳しい内容は notes に）");
        }
    }

    static readonly HashSet<string> NonSymbolWords = new(StringComparer.OrdinalIgnoreCase) { "cs", "xaml", "csproj", "config", "json", "xml", "resx", "sln", "props", "targets" };

    /// <summary>人が読む記号名（<c>Class.Method(int)</c>）から、ファイルの本文で探す識別子（最後の名前）を取り出す。識別子にならなければ null（照合しない）。</summary>
    public static string? HintIdentifier(string hint)
    {
        var h = Regex.Replace(Regex.Replace(hint, @"\(.*$", ""), @"<[^>]*>", "").Trim();
        var last = h.Split(['.', '#', ':', '/', ' '], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        // 英数字の名前だけ照合する（日本語の説明文・ファイル名の拡張子を、記号名として探して誤報しないため）
        if (last is null || !Regex.IsMatch(last, @"^[A-Za-z_][A-Za-z0-9_]*$")) return null;
        return NonSymbolWords.Contains(last) ? null : last;
    }

    static string? ReadText(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Length > 4 * 1024 * 1024 ? null : File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- 機能・アイテムに結び付いていないソースファイル（取りこぼしの目安）----

    static void Coverage(ImportPackage pkg, ImportEnv env, string rootPath, List<Diag> d, string fileName)
    {
        env.Roots.TryGetValue(pkg.Root, out var cfg);
        var langs = cfg?.Lang ?? [Lang.CSharp];
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (langs.Contains(Lang.CSharp)) { exts.Add(".cs"); exts.Add(".xaml"); }
        if (langs.Contains(Lang.Java)) exts.Add(".java");
        if (langs.Contains(Lang.Python)) exts.Add(".py");
        if (langs.Contains(Lang.Rust)) exts.Add(".rs");
        if (langs.Contains(Lang.C) || langs.Contains(Lang.Cpp)) { exts.Add(".c"); exts.Add(".cpp"); exts.Add(".h"); exts.Add(".hpp"); }
        var exclude = new GlobSet(cfg?.Exclude ?? []);

        var files = new List<string>();
        Walk(rootPath, "", files, exts, exclude);
        if (files.Count == 0) return;

        var refs = new List<string>();
        refs.AddRange(pkg.Features.SelectMany(f => f.Files));
        refs.AddRange(pkg.Changes.SelectMany(c => c.Items).Where(i => i.Target is { } t && (t.Root is null || t.Root == pkg.Root)).Select(i => i.Target!.File));
        var exact = new HashSet<string>(refs.Where(r => !r.EndsWith('/')), StringComparer.OrdinalIgnoreCase);
        var dirs = refs.Where(r => r.EndsWith('/')).ToList();
        bool Covered(string f) => exact.Contains(f) || dirs.Any(x => f.StartsWith(x, StringComparison.OrdinalIgnoreCase));

        var uncovered = files.Where(f => !Covered(f)).ToList();
        var pct = 100.0 * (files.Count - uncovered.Count) / files.Count;
        var top = uncovered.GroupBy(f => string.Join('/', f.Split('/').Take(Math.Min(2, f.Split('/').Length - 1)).DefaultIfEmpty("(root 直下)")))
            .OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} {g.Count()}");
        d.Add(new Diag(Severity.Info, "I_IMPORT_COVERAGE", fileName, "", 0,
            $"ソース {files.Count} ファイルのうち、機能・アイテムに結び付いたのは {files.Count - uncovered.Count}（{pct:0}%）。結び付いていないフォルダ（上位）: {(uncovered.Count == 0 ? "なし" : string.Join("、", top))}"));
    }

    static void Walk(string abs, string rel, List<string> files, HashSet<string> exts, GlobSet exclude)
    {
        IEnumerable<string> entries;
        try { entries = Directory.EnumerateFileSystemEntries(abs); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var e in entries)
        {
            var name = Path.GetFileName(e);
            var r = rel.Length == 0 ? name : rel + "/" + name;
            if (Directory.Exists(e))
            {
                if (SkippedDirs.Contains(name, StringComparer.OrdinalIgnoreCase) || exclude.IsMatch(r + "/")) continue;
                Walk(e, r, files, exts, exclude);
            }
            else if (exts.Contains(Path.GetExtension(name)) && !IsGenerated(name) && !exclude.IsMatch(r)) files.Add(r);
        }
    }

    static bool IsGenerated(string name) =>
        name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
        || name.Equals("AssemblyInfo.cs", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".AssemblyAttributes.cs", StringComparison.OrdinalIgnoreCase);
}
