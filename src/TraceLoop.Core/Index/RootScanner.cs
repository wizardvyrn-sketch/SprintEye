using System.Diagnostics;
using System.Text.RegularExpressions;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Index;

/// <summary>除外パターン（<c>**/bin/**</c> など）。<c>**</c> は任意の深さ、<c>*</c> は 1 階層の中の任意の文字列、<c>?</c> は 1 文字。区切りは <c>/</c>。</summary>
public sealed class GlobSet
{
    readonly List<Regex> _rx;

    public GlobSet(IEnumerable<string> patterns) => _rx = [.. patterns.Select(ToRegex)];

    static Regex ToRegex(string glob)
    {
        var s = glob.Replace('\\', '/').TrimStart('/');
        var sb = new System.Text.StringBuilder("^");
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '*' && i + 1 < s.Length && s[i + 1] == '*')
            {
                i++;
                if (i + 1 < s.Length && s[i + 1] == '/') { i++; sb.Append("(?:.*/)?"); }   // 「**/」は 0 階層以上
                else sb.Append(".*");
            }
            else if (s[i] == '*') sb.Append("[^/]*");
            else if (s[i] == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(s[i].ToString()));
        }
        return new Regex(sb.Append('$').ToString(), RegexOptions.Compiled | RegexOptions.IgnoreCase);
    }

    public bool IsMatch(string relPath) => _rx.Any(r => r.IsMatch(relPath));
}

/// <param name="Others">0.90A: root の言語の設定に入っていないプログラムのファイル（拡張子 → 件数）。解析の対象外だと分かるように出す。</param>
public sealed record RootScanResult(string Name, string? Path, bool Reachable, long Files, long Bytes, IReadOnlyDictionary<string, long> ByLanguage, long Ms,
    IReadOnlyDictionary<string, long>? Others = null);

/// <summary>
/// root（ソースの置き場所）の走査: 到達できるか、言語ごとのソースのファイル数・大きさ。内容は読まない（大きさだけ。読み取り専用）。
/// 解析（関数・呼び出しなど）は MVP 順 2 で、この走査の結果と同じ範囲に対して行う。
/// </summary>
public static class RootScanner
{
    /// <summary>言語ごとのソースの拡張子（解析の対象にするファイルの目安）。</summary>
    static readonly Dictionary<Lang, string[]> Extensions = new()
    {
        [Lang.CSharp] = [".cs", ".xaml"], [Lang.Java] = [".java"], [Lang.Rust] = [".rs"], [Lang.Python] = [".py"],
        [Lang.C] = [".c", ".h"], [Lang.Cpp] = [".cpp", ".cc", ".cxx", ".hpp", ".hh", ".h"], [Lang.Ladder] = [],
    };

    /// <summary>版の管理用のフォルダは、除外の指定がなくても入らない。</summary>
    static readonly HashSet<string> AlwaysSkipped = new(StringComparer.OrdinalIgnoreCase) { ".git", ".svn", ".hg" };

    /// <summary>設定に無い言語でも件数を出す拡張子（プログラムのファイル）。</summary>
    static readonly HashSet<string> ProgramExtensions = new(Extensions.Values.SelectMany(x => x).Concat([".js", ".mjs", ".cjs", ".jsx", ".ts", ".tsx", ".kt", ".go", ".vb", ".fs", ".rb", ".php", ".swift", ".dart"]), StringComparer.OrdinalIgnoreCase);

    /// <summary>0.90A: 取り込んだ部品のフォルダ（Python の仮想環境・npm）。自分のソースではないので、C# のほかは数えない・読まない（C# は解析部品の範囲と揃えるため、今までどおり root の除外だけで決める）。</summary>
    public static bool IsVendorDir(string name) => name is ".venv" or "venv" or "site-packages" or "__pycache__" or "node_modules";

    public static RootScanResult Scan(RootConfig root, string? path)
    {
        var sw = Stopwatch.StartNew();
        if (path is null || !Directory.Exists(path)) return new RootScanResult(root.Name, path, false, 0, 0, new Dictionary<string, long>(), sw.ElapsedMilliseconds);

        var exclude = new GlobSet(root.Exclude);
        var byExt = new Dictionary<string, Lang>(StringComparer.OrdinalIgnoreCase);
        foreach (var lang in root.Lang) foreach (var ext in Extensions[lang]) byExt.TryAdd(ext, lang);
        var byLang = new Dictionary<string, long>(); var others = new SortedDictionary<string, long>(StringComparer.Ordinal);
        long files = 0, bytes = 0;

        void Walk(string dir, string rel, bool vendor)
        {
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos(); }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return; }
            foreach (var e in entries)
            {
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;   // リンクはたどらない（循環と、root の外へ出るのを避ける）
                var r = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
                if (e is DirectoryInfo d)
                {
                    if (AlwaysSkipped.Contains(d.Name) || exclude.IsMatch(r + "/_")) continue;   // 「**/bin/**」が bin フォルダそのものに当たるよう、中の仮のファイルで調べる
                    Walk(d.FullName, r, vendor || IsVendorDir(d.Name));
                }
                else if (e is FileInfo f && byExt.TryGetValue(f.Extension, out var lang) && !exclude.IsMatch(r))
                {
                    if (vendor && lang != Lang.CSharp) continue;
                    files++; bytes += f.Length;
                    var key = Jp.Name(lang);
                    byLang[key] = byLang.GetValueOrDefault(key) + 1;
                }
                else if (!vendor && e is FileInfo o && ProgramExtensions.Contains(o.Extension) && !byExt.ContainsKey(o.Extension) && !exclude.IsMatch(r))
                    others[o.Extension.ToLowerInvariant()] = others.GetValueOrDefault(o.Extension.ToLowerInvariant()) + 1;
            }
        }
        Walk(path, "", false);
        return new RootScanResult(root.Name, path, true, files, bytes, byLang, sw.ElapsedMilliseconds, others);
    }
}
