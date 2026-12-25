using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TraceLoop.Core.Index;

namespace TraceLoop.Analyzers.CSharp;

/// <summary>解析の対象範囲（root のフォルダと、除外のパターン）。bin・obj・.git・node_modules は常に外す。パスは root からの相対で判定する。</summary>
public sealed class SourceScope(string dir, IEnumerable<string> exclude)
{
    public string Dir { get; } = Path.GetFullPath(dir);
    readonly GlobSet _exclude = new(exclude);

    public string Rel(string path) => Path.GetRelativePath(Dir, path).Replace(Path.DirectorySeparatorChar, '/');

    public bool IsExcluded(string path)
    {
        var rel = Rel(path);
        if (rel.StartsWith("..", StringComparison.Ordinal)) return false;   // root の外（生成コードの仮の名前など）は判定しない
        var segs = rel.Split('/');
        if (segs.Any(s => s is "bin" or "obj" or ".git" or "node_modules")) return true;
        return _exclude.IsMatch(rel) || segs.Take(segs.Length - 1).Select((_, i) => string.Join('/', segs.Take(i + 1)) + "/_").Any(_exclude.IsMatch);
    }
}

public sealed record ProjectInfo(string Path, string Dir, string Name, string AssemblyName, string Sdk, Dictionary<string, string> Props,
    List<string> ProjectRefs, List<(string Id, string Version)> Packages, List<string> UsingInclude, List<string> UsingRemove,
    List<string> InternalsVisibleTo, List<string> Notes)
{
    public string Tfm => Props.GetValueOrDefault("TargetFramework", "");
    /// <summary>TargetFrameworks の残り（先頭は <see cref="Tfm"/>）。1 つだけなら空。</summary>
    public List<string> OtherTfms { get; init; } = [];
    /// <summary>FrameworkReference（Web SDK の暗黙の分を含む）。</summary>
    public List<string> Frameworks { get; init; } = [];
    /// <summary>Compile の Include / Remove（書いた順。パスはプロジェクトのフォルダからの相対のまま）。</summary>
    public List<(bool Add, string Spec, string? Exclude)> CompileOps { get; init; } = [];
    public bool DefaultCompile => !Off("EnableDefaultItems") && !Off("EnableDefaultCompileItems");
    bool Off(string n) => Props.TryGetValue(n, out var v) && v.Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
    public bool Flag(string n) => Props.TryGetValue(n, out var v) && v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase);
    public bool Enabled(string n) => Props.TryGetValue(n, out var v) && (v.Trim().Equals("enable", StringComparison.OrdinalIgnoreCase) || v.Trim().Equals("true", StringComparison.OrdinalIgnoreCase));
}

/// <param name="BranchTrees">0.91A [仮案-83]: 主の TFM で数えたファイルのうち、この TFM では #if の別の側が有効になるもの。足りない関数・呼び出し・読み書きを足すのにだけ使い、件数と質には数えない。</param>
public sealed record Built(ProjectInfo Project, CSharpCompilation Compilation, List<SyntaxTree> UserTrees, List<SyntaxTree> GeneratedTrees, List<string> Notes, Dictionary<string, int> Stats, List<SyntaxTree> BranchTrees);

/// <summary>
/// 解析の入力の再現（spec 02 U-02-3、R-02・R-19）。csproj（と Directory.Build.props）から、Roslyn の <see cref="Compilation"/> を作るのに要る入力を再現する。
/// MSBuild は呼ばない（SDK の評価を自前で近似する）。
///   設定: TargetFramework(s)・条件（MsBuildCondition）・Compile の Include/Remove・LangVersion・Nullable・ImplicitUsings（SDK ごとの差）・Using 項目・InternalsVisibleTo・シンボル・OutputType（Worker・Web SDK は Exe）
///   参照: 参照パック（SDK 同梱。無ければ共有ランタイムで代用）・NuGet（project.assets.json。無ければ ~/.nuget のキャッシュ + nuspec）・ProjectReference（推移的）
///   生成コード: XAML から合成（x:Name のフィールド・InitializeComponent・ハンドラの配線・Main）。obj の本物は使わない（取り出し直後でも同じ結果にするため）
/// </summary>
public static class InputBuilder
{
    /// <summary>.NET の場所。環境変数 DOTNET_ROOT、なければ実行中のランタイムから逆算する。</summary>
    public static string DotnetRoot { get; } = Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } e && Directory.Exists(Path.Combine(e, "packs")) ? e
        : Path.GetFullPath(Path.Combine(System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));

    static readonly Dictionary<string, MetadataReference> RefCache = new(StringComparer.OrdinalIgnoreCase);
    static MetadataReference Ref(string p) { lock (RefCache) return RefCache.TryGetValue(p, out var r) ? r : RefCache[p] = MetadataReference.CreateFromFile(p); }

    // ---------------- csproj の読み取り ----------------

    /// <summary>
    /// [仮案-77]（0.88A）TargetFramework があればそれ、無く TargetFrameworks だけなら先頭を主にする（PC に依らず同じ結果にするため、参照の有無では選ばない）。
    /// 残りは <see cref="ProjectInfo.OtherTfms"/> に入れ、主に入らないファイルだけを別のコンパイルで足す（<see cref="BuildAll"/>）。
    /// </summary>
    public static ProjectInfo ReadProject(string csproj, string? tfm = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(csproj))!;
        var props = new Dictionary<string, string>(); var notes = new List<string>();
        var refs = new List<string>(); var pkgs = new List<(string, string)>(); var uInc = new List<string>(); var uRem = new List<string>(); var ivt = new List<string>();
        var frameworks = new List<string>(); var compile = new List<(bool, string, string?)>();
        // Directory.Build.props は外側から内側の順に読む（後勝ち）。MSBuild は最も近い 1 つだけを読むが、Import で上位を読む作りが普通なので全部読む近似
        var chain = new List<string>();
        for (var d = dir; d is not null; d = Path.GetDirectoryName(d)) { var f = Path.Combine(d, "Directory.Build.props"); if (File.Exists(f)) chain.Add(f); }
        chain.Reverse(); chain.Add(Path.GetFullPath(csproj));
        var roots = chain.Select(f => XDocument.Load(f).Root!).ToList();
        var sdk = (string?)roots[^1].Attribute("Sdk") ?? "";

        // 1 回目: 条件の付かない設定から TFM を決める（条件は TFM を見ることが多いので先に要る）
        string single = "", multi = "";
        foreach (var p in roots.SelectMany(r => r.Elements("PropertyGroup")).Where(g => g.Attribute("Condition") is null).Elements().Where(e => e.Attribute("Condition") is null))
            if (p.Name.LocalName == "TargetFramework") single = p.Value.Trim(); else if (p.Name.LocalName == "TargetFrameworks") multi = p.Value.Trim();
        var tfms = single.Length > 0 ? [single] : multi.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(t => !t.Contains("$(")).Distinct().ToList();
        var chosen = tfm ?? tfms.FirstOrDefault() ?? "";
        if (tfm is null && tfms.Count > 1) notes.Add($"TargetFrameworks の先頭 {chosen} で解析（{string.Join("・", tfms.Skip(1))} は、そこだけにあるファイルを足す）");

        // 2 回目: 条件を評価しながら読む。評価できない条件は、設定は読まず・項目は読む（どちらも注記に出す）
        bool Take(XElement e, bool unknown)
        {
            if (e.Attribute("Condition") is not { } c) return true;
            if (MsBuildCondition.Eval(c.Value, props, chosen) is { } v) return v;
            notes.Add($"評価できない条件を{(unknown ? "満たすとみなした" : "満たさないとみなした")}（{e.Name.LocalName}）: {c.Value.Trim()}");
            return unknown;
        }
        foreach (var root in roots)
            foreach (var g in root.Elements())
                if (g.Name.LocalName == "PropertyGroup")
                {
                    if (!Take(g, false)) continue;
                    foreach (var p in g.Elements()) if (Take(p, false)) props[p.Name.LocalName] = p.Value.Trim();
                }
                else if (g.Name.LocalName == "ItemGroup")
                {
                    if (!Take(g, true)) continue;
                    foreach (var it in g.Elements())
                    {
                        string? inc = (string?)it.Attribute("Include"), rem = (string?)it.Attribute("Remove");
                        if (it.Name.LocalName is not ("ProjectReference" or "PackageReference" or "Using" or "InternalsVisibleTo" or "FrameworkReference" or "Compile") || !Take(it, true)) continue;
                        switch (it.Name.LocalName)
                        {
                            case "ProjectReference" when inc is not null: refs.Add(Path.GetFullPath(Path.Combine(dir, inc.Replace('\\', '/')))); break;
                            case "PackageReference" when inc is not null: pkgs.Add((inc, (string?)it.Attribute("Version") ?? it.Element("Version")?.Value ?? "")); break;
                            case "Using": if (inc is not null) uInc.Add(inc); if (rem is not null) uRem.Add(rem); break;
                            case "InternalsVisibleTo" when inc is not null: ivt.Add(inc); break;
                            case "FrameworkReference" when inc is not null: frameworks.Add(inc); break;
                            case "Compile" when (inc ?? rem) is { } spec:
                                if (spec.Contains("$(") || spec.Contains("@(")) { notes.Add($"Compile の変数は未対応: {spec}"); break; }
                                compile.Add((inc is not null, spec, (string?)it.Attribute("Exclude")));
                                break;
                        }
                    }
                }
        if (chosen.Length > 0) props["TargetFramework"] = chosen;
        if (sdk.EndsWith(".Sdk.Web", StringComparison.Ordinal)) frameworks.Add("Microsoft.AspNetCore.App");
        var name = Path.GetFileNameWithoutExtension(csproj);
        return new ProjectInfo(Path.GetFullPath(csproj), dir, name, props.GetValueOrDefault("AssemblyName", name), sdk, props, refs, pkgs, uInc, uRem, ivt, notes.Distinct().ToList())
        { OtherTfms = tfm is null ? tfms.Skip(1).ToList() : [], Frameworks = frameworks.Distinct().ToList(), CompileOps = compile };
    }

    /// <summary>プロジェクトがコンパイルする .cs（既定の **/*.cs に Compile の Include / Remove を書いた順に当てる）。フォルダの中は対象範囲の除外を当て、外のリンクはそのまま返す。</summary>
    public static List<string> CompileFiles(ProjectInfo p, SourceScope scope, List<string> notes)
    {
        List<string> Under(string d) => Directory.Exists(d) ? Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories).Select(Path.GetFullPath).ToList() : [];
        var set = p.DefaultCompile ? Under(p.Dir).Where(f => !scope.IsExcluded(f)).ToHashSet() : [];
        foreach (var (add, spec, exclude) in p.CompileOps)
        {
            var except = (exclude ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => Pattern(p.Dir, x)).ToList();
            foreach (var one in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var rx = Pattern(p.Dir, one);
                if (!add) { set.RemoveWhere(f => rx.IsMatch(Slash(f))); continue; }
                var norm = one.Replace('\\', '/');
                if (norm.IndexOfAny(['*', '?']) < 0)
                {
                    var f = Path.GetFullPath(Path.Combine(p.Dir, norm));
                    if (File.Exists(f)) set.Add(f); else notes.Add($"Compile のファイルが無い: {one}");
                    continue;
                }
                var fix = norm[..norm.IndexOfAny(['*', '?'])];
                var from = Path.GetFullPath(Path.Combine(p.Dir, fix.Contains('/') ? fix[..fix.LastIndexOf('/')] : "."));
                set.UnionWith(Under(from).Where(f => !scope.IsExcluded(f) && rx.IsMatch(Slash(f)) && !except.Any(x => x.IsMatch(Slash(f)))));
            }
        }
        return [.. set.OrderBy(f => f, StringComparer.Ordinal)];
    }

    static string Slash(string f) => f.Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>MSBuild の項目の書き方（<c>**</c>・<c>*</c>・<c>?</c>、プロジェクトのフォルダからの相対）を、絶対パスに当てる正規表現にする。</summary>
    static Regex Pattern(string dir, string spec)
    {
        var abs = new List<string>(Slash(dir).TrimEnd('/').Split('/'));
        var norm = spec.Replace('\\', '/');
        if (Path.IsPathRooted(norm)) abs = [];
        foreach (var seg in norm.Split('/')) { if (seg is "." or "" && abs.Count > 0) continue; if (seg == "..") { if (abs.Count > 1) abs.RemoveAt(abs.Count - 1); } else abs.Add(seg); }
        var rx = Regex.Escape(string.Join('/', abs)).Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex("^" + rx + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // ---------------- 暗黙の using（SDK ごとの差） ----------------
    // Microsoft.NET.Sdk: 7 つ。UseWPF は System.IO・System.Net.Http を外し、UseWindowsForms は System.Drawing・System.Windows.Forms を足す。
    // Worker SDK は Microsoft.Extensions の 4 つ、Web SDK はそれと ASP.NET Core の 5 つを足す。
    public static List<string> ImplicitUsings(ProjectInfo p)
    {
        var list = new List<string>();
        if (p.Enabled("ImplicitUsings"))
        {
            list.AddRange(["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"]);
            if (p.Flag("UseWPF")) { list.Remove("System.IO"); list.Remove("System.Net.Http"); }
            if (p.Flag("UseWindowsForms")) { list.Add("System.Drawing"); list.Add("System.Windows.Forms"); }
            if (p.Sdk.Contains("Sdk.Worker")) list.AddRange(["Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging"]);
            else if (p.Sdk.EndsWith(".Sdk.Web", StringComparison.Ordinal))
                list.AddRange(["System.Net.Http.Json", "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Routing",
                    "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging"]);
            else if (p.Sdk.Contains("Web")) p.Notes.Add($"{p.Sdk} の暗黙 using は未対応");
        }
        list.AddRange(p.UsingInclude.Where(u => !list.Contains(u)));
        list.RemoveAll(p.UsingRemove.Contains);
        return list;
    }

    // ---------------- 参照 ----------------
    static (int major, string tfmDir) TfmParts(string tfm)
    {
        var m = Regex.Match(tfm, @"^net(\d+)\.(\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), $"net{m.Groups[1].Value}.{m.Groups[2].Value}") : (0, "");
    }

    static Version VersionOf(string? v) => Version.TryParse(Regex.Replace(v ?? "", @"[-+].*$", ""), out var x) ? x : new Version(0, 0);

    static string? PickPack(string pack, int major, List<string> notes)
    {
        var root = Path.Combine(DotnetRoot, "packs", pack);
        if (!Directory.Exists(root))
        {
            // Windows 以外の PC でも、-windows を restore すると参照パックが NuGet のキャッシュに入る（中の並びは packs と同じ）
            root = Path.Combine(NugetRoot, pack.ToLowerInvariant());
            if (!Directory.Exists(root)) { notes.Add($"参照パックが無い: {pack}"); return null; }
        }
        var vers = Directory.GetDirectories(root).Select(Path.GetFileName).OrderByDescending(VersionOf).ToList();
        var v = vers.FirstOrDefault(x => x!.StartsWith(major + ".")) ?? vers.FirstOrDefault();
        if (v is null) return null;
        if (!v.StartsWith(major + ".")) notes.Add($"{pack}: {major}.x が無く {v} で代用");
        return Path.Combine(root, v);
    }

    static bool IsManaged(string f) { try { System.Reflection.AssemblyName.GetAssemblyName(f); return true; } catch (Exception e) when (e is BadImageFormatException or IOException) { return false; } }

    /// <summary>要るフレームワーク（基本のほか、FrameworkReference・UseWPF / UseWindowsForms。ProjectReference の先の FrameworkReference も推移的に流れる）。</summary>
    static List<string> Frameworks(ProjectInfo p, Func<string, ProjectInfo?>? resolve)
    {
        var list = new List<string> { "Microsoft.NETCore.App" }; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Flow(ProjectInfo q)
        {
            foreach (var f in q.Frameworks) list.Add(f.StartsWith("Microsoft.WindowsDesktop.App", StringComparison.OrdinalIgnoreCase) ? "Microsoft.WindowsDesktop.App" : f);
            foreach (var r in q.ProjectRefs) if (seen.Add(r) && resolve?.Invoke(r) is { } d) Flow(d);
        }
        Flow(p);
        if (p.Flag("UseWPF") || p.Flag("UseWindowsForms")) list.Add("Microsoft.WindowsDesktop.App");
        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>共有ランタイムの実装アセンブリ（SDK の参照パックが無い PC の代用）。</summary>
    static List<string> RuntimeRefs(string framework, int major, List<string> notes)
    {
        var root = Path.Combine(DotnetRoot, "shared", framework);
        if (!Directory.Exists(root)) { notes.Add($"共有ランタイムが無い: {framework}"); return []; }
        var v = Directory.GetDirectories(root).Select(Path.GetFileName).OrderByDescending(VersionOf).FirstOrDefault(x => x!.StartsWith(major + "."));
        if (v is null) { notes.Add($"{framework} {major}.x が無い"); return []; }
        notes.Add($"参照パックが無いので共有ランタイムで代用: {framework}");
        return Directory.GetFiles(Path.Combine(root, v), "*.dll").Where(IsManaged).ToList();
    }

    public static List<string> FrameworkRefs(ProjectInfo p, List<string> notes, Func<string, ProjectInfo?>? resolve = null)
    {
        var (major, dir) = TfmParts(p.Tfm);
        if (IsNetStandard(p.Tfm)) return NetStandardRefs(p.Tfm, notes);
        var all = new List<string>();
        if (major == 0) { notes.Add($"TargetFramework を解釈できない: '{p.Tfm}'"); return all; }
        foreach (var fw in Frameworks(p, resolve))
        {
            var pack = PickPack(fw + ".Ref", major, notes);
            var refDir = pack is null ? null : Path.Combine(pack, "ref", dir);
            if (refDir is not null && !Directory.Exists(refDir)) refDir = Directory.Exists(Path.Combine(pack!, "ref")) ? Directory.GetDirectories(Path.Combine(pack!, "ref")).FirstOrDefault() : null;
            all.AddRange(refDir is null ? RuntimeRefs(fw, major, notes) : Directory.GetFiles(refDir, "*.dll"));
        }
        return all;
    }

    static bool IsNetStandard(string tfm) => tfm.StartsWith("netstandard", StringComparison.Ordinal);

    /// <summary>netstandard の参照: 2.1 は SDK の参照パック、2.0 は NuGet のキャッシュの NETStandard.Library。どちらも無ければ、実行中の .NET の参照パックで代用する（API はほぼ含む。注記に出す）。</summary>
    static List<string> NetStandardRefs(string tfm, List<string> notes)
    {
        foreach (var (root, sub) in new[] { (Path.Combine(DotnetRoot, "packs", "NETStandard.Library.Ref"), Path.Combine("ref", tfm)), (Path.Combine(NugetRoot, "netstandard.library"), Path.Combine("build", tfm, "ref")) })
            if (Directory.Exists(root))
                foreach (var v in Directory.GetDirectories(root).OrderByDescending(d => VersionOf(Path.GetFileName(d))))
                    if (Directory.Exists(Path.Combine(v, sub))) return [.. Directory.GetFiles(Path.Combine(v, sub), "*.dll")];
        notes.Add($"{tfm} の参照が無いので .NET の参照パックで代用");
        var core = PickPack("Microsoft.NETCore.App.Ref", Environment.Version.Major, notes);
        return core is null ? RuntimeRefs("Microsoft.NETCore.App", Environment.Version.Major, notes) : Directory.GetDirectories(Path.Combine(core, "ref")).Take(1).SelectMany(d => Directory.GetFiles(d, "*.dll")).ToList();
    }

    static string NugetRoot => Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } e ? e : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    static readonly Lazy<HashSet<string>> FrameworkNames = new(() =>
    {
        var core = PickPack("Microsoft.NETCore.App.Ref", Environment.Version.Major, []);
        var d = core is null ? "" : Directory.GetDirectories(Path.Combine(core, "ref")).FirstOrDefault() ?? "";
        return Directory.Exists(d) ? Directory.GetFiles(d, "*.dll").Select(f => Path.GetFileNameWithoutExtension(f)!).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];   // フレームワークが持つ分（System.* の依存）はパッケージ不要
    });

    // project.assets.json の compile 資産（restore 済みの場合の、MSBuild と同じ答え）
    public static List<string>? AssetsRefs(ProjectInfo p, List<string> notes)
    {
        var f = Path.Combine(p.Dir, "obj", "project.assets.json");
        if (!File.Exists(f)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(f));
        var root = doc.RootElement;
        var folders = root.GetProperty("packageFolders").EnumerateObject().Select(o => o.Name).ToList();
        var targets = root.GetProperty("targets").EnumerateObject().Where(t => !t.Name.Contains('/')).ToList();
        // 名前は net10.0-windows が net10.0-windows7.0、netstandard2.0 が .NETStandard,Version=v2.0 になる。net10.0 が net10.0-windows7.0 に当たらないよう、完全一致を先に見る
        var std = IsNetStandard(p.Tfm) ? ".NETStandard,Version=v" + p.Tfm["netstandard".Length..] : null;
        var tgt = targets.FirstOrDefault(t => t.Name == p.Tfm || t.Name == std);
        if (tgt.Value.ValueKind != JsonValueKind.Object && p.Tfm.Contains('-')) tgt = targets.FirstOrDefault(t => t.Name.StartsWith(p.Tfm, StringComparison.Ordinal));
        if (tgt.Value.ValueKind != JsonValueKind.Object) { notes.Add("assets に該当の TFM が無い"); return null; }
        var res = new List<string>();
        foreach (var lib in tgt.Value.EnumerateObject())
        {
            if (!lib.Value.TryGetProperty("type", out var ty) || ty.GetString() != "package" || !lib.Value.TryGetProperty("compile", out var comp)) continue;
            var idver = lib.Name.Split('/');
            foreach (var c in comp.EnumerateObject().Where(c => c.Name.EndsWith(".dll")))
                foreach (var fo in folders)
                {
                    var path = Path.Combine(fo, idver[0].ToLowerInvariant(), idver[1], c.Name);
                    if (File.Exists(path)) { res.Add(path); break; }
                }
        }
        return res;
    }

    // restore していない場合: ~/.nuget のキャッシュと nuspec の依存で近似する
    static readonly string[] LibPref = ["net10.0", "net9.0", "net8.0", "net7.0", "net6.0", "net5.0", "netcoreapp3.1", "netstandard2.1", "netstandard2.0", "netstandard1.6", "netstandard1.5", "netstandard1.4", "netstandard1.3", "netstandard1.2", "netstandard1.1", "netstandard1.0"];

    static string? PickVersion(string id, string range)
    {
        var d = Path.Combine(NugetRoot, id.ToLowerInvariant());
        if (!Directory.Exists(d)) return null;
        var have = Directory.GetDirectories(d).Select(Path.GetFileName).Where(v => Version.TryParse(Regex.Replace(v!, @"[-+].*$", ""), out _)).OrderByDescending(VersionOf).ToList();
        var lower = Regex.Match(range, @"[\[\(]?\s*([0-9][0-9A-Za-z\.\-\*]*)").Groups[1].Value;
        if (lower.Contains('*')) { var pre = lower.Split('*')[0]; return have.FirstOrDefault(v => v!.StartsWith(pre)) ?? have.FirstOrDefault(); }
        return have.FirstOrDefault(v => v == lower) ?? have.FirstOrDefault();
    }

    static string? LibDir(string pkgDir)
    {
        var lib = Path.Combine(pkgDir, "lib");
        if (!Directory.Exists(lib)) return null;
        foreach (var t in LibPref) { var d = Path.Combine(lib, t); if (Directory.Exists(d) && Directory.GetFiles(d, "*.dll").Length > 0) return d; }
        return null;
    }

    static string? GroupTfm(string? g)
    {
        if (g is null) return null;
        var m = Regex.Match(g, @"^\.NETCoreApp(\d+\.\d+)$");
        if (m.Success) return "net" + m.Groups[1].Value;
        m = Regex.Match(g, @"^\.NETStandard(\d+\.\d+)$");
        return m.Success ? "netstandard" + m.Groups[1].Value : null;
    }

    public static List<string> CacheRefs(ProjectInfo p, List<string> notes, Func<string, ProjectInfo?>? resolve = null)
    {
        var res = new List<string>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string id, string range)
        {
            var v = PickVersion(id, range);
            if (v is null) { if (!FrameworkNames.Value.Contains(id)) notes.Add($"NuGet のキャッシュに無い: {id}"); return; }
            if (!seen.Add(id + "/" + v)) return;
            var dir = Path.Combine(NugetRoot, id.ToLowerInvariant(), v);
            if (LibDir(dir) is { } ld) res.AddRange(Directory.GetFiles(ld, "*.dll"));
            var nuspec = Directory.GetFiles(dir, "*.nuspec").FirstOrDefault();
            if (nuspec is null) return;
            var xdoc = XDocument.Load(nuspec);
            var groups = xdoc.Descendants().Where(e => e.Name.LocalName == "group" && e.Parent?.Name.LocalName == "dependencies").ToList();
            var best = groups.Select(g => (g, t: GroupTfm((string?)g.Attribute("targetFramework")))).Where(x => x.t is not null)
                .OrderBy(x => Array.IndexOf(LibPref, x.t)).FirstOrDefault(x => Array.IndexOf(LibPref, x.t) >= 0);
            var chosen = best.g ?? groups.FirstOrDefault(g => g.Attribute("targetFramework") is null);
            // グループを使わず <dependencies> の直下に並べる書き方（xunit など）
            var deps = chosen is not null ? chosen.Elements().Where(e => e.Name.LocalName == "dependency")
                : xdoc.Descendants().Where(e => e.Name.LocalName == "dependency" && e.Parent?.Name.LocalName == "dependencies");
            foreach (var dep in deps) Add((string)dep.Attribute("id")!, (string?)dep.Attribute("version") ?? "");
        }
        foreach (var (id, ver) in p.Packages) Add(id, ver);
        // NuGet は ProjectReference 先の PackageReference も推移的に流す（assets.json はこれを含む）
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Flow(ProjectInfo q) { foreach (var r in q.ProjectRefs) if (visited.Add(r) && resolve?.Invoke(r) is { } d) { foreach (var (id, ver) in d.Packages) Add(id, ver); Flow(d); } }
        Flow(p);
        return res;   // テストの基盤など、build/ の props 経由で入る参照は読めない
    }

    // ---------------- 生成コード（XAML から合成） ----------------
    static readonly string[] WpfNs = ["System.Windows", "System.Windows.Controls", "System.Windows.Controls.Primitives", "System.Windows.Data", "System.Windows.Documents", "System.Windows.Input",
        "System.Windows.Media", "System.Windows.Media.Animation", "System.Windows.Media.Imaging", "System.Windows.Media.Media3D", "System.Windows.Navigation", "System.Windows.Shapes", "System.Windows.Shell",
        "System.Windows.Ink", "System.Windows.Controls.Ribbon", "System.Windows.Automation", "System.Windows.Markup"];

    static Dictionary<string, string> WpfTypeIndex(IEnumerable<MetadataReference> refs)
    {
        var idx = new Dictionary<string, string>();
        var c = CSharpCompilation.Create("idx", references: refs);
        foreach (var ns in WpfNs)
        {
            INamespaceSymbol? nsym = c.GlobalNamespace;
            foreach (var part in ns.Split('.')) nsym = nsym?.GetNamespaceMembers().FirstOrDefault(x => x.Name == part);
            if (nsym is null) continue;
            foreach (var t in nsym.GetTypeMembers().Where(t => t.DeclaredAccessibility == Accessibility.Public)) idx.TryAdd(t.Name, ns + "." + t.Name);
        }
        return idx;
    }

    /// <summary>XAML から、x:Class の部分クラス（x:Name のフィールド・InitializeComponent・ハンドラの配線・アプリの Main）を合成する。</summary>
    static IEnumerable<(string Path, string Code)> XamlGenerated(ProjectInfo p, SourceScope scope, IEnumerable<string> userMethodNames, Dictionary<string, string> wpf, Dictionary<string, int> stats)
    {
        var methods = new HashSet<string>(userMethodNames);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (var f in Directory.EnumerateFiles(p.Dir, "*.xaml", SearchOption.AllDirectories).Where(f => !scope.IsExcluded(f)).OrderBy(f => f, StringComparer.Ordinal))
        {
            XDocument doc;
            try { doc = XDocument.Load(f); } catch (System.Xml.XmlException) { stats["xaml-parse-error"] = stats.GetValueOrDefault("xaml-parse-error") + 1; continue; }
            var root = doc.Root!;
            var cls = (string?)root.Attribute(x + "Class");
            if (cls is null) continue;
            string TypeOf(XElement e)
            {
                var ns = e.Name.NamespaceName; var local = e.Name.LocalName;
                if (ns == "http://schemas.microsoft.com/winfx/2006/xaml/presentation")
                {
                    if (wpf.TryGetValue(local, out var full)) return "global::" + full;
                    stats["xaml-type-unresolved"] = stats.GetValueOrDefault("xaml-type-unresolved") + 1; return "object";
                }
                var m = Regex.Match(ns, @"^clr-namespace:([\w\.]+)");
                if (m.Success) return "global::" + m.Groups[1].Value + "." + local;
                stats["xaml-type-unresolved"] = stats.GetValueOrDefault("xaml-type-unresolved") + 1; return "object";
            }
            var sb = new StringBuilder(); var wire = new StringBuilder();
            int split = cls.LastIndexOf('.');
            var nsName = split > 0 ? cls[..split] : ""; var cname = cls[(split + 1)..];
            var baseType = TypeOf(root);
            foreach (var el in root.DescendantsAndSelf())
            {
                // テンプレート・スタイルの中の x:Name は、ルートのクラスのフィールドにならない（実行時にテンプレートごとに生成される）
                if (el.Ancestors().Any(a => a.Name.LocalName is "ControlTemplate" or "DataTemplate" or "HierarchicalDataTemplate" or "ItemsPanelTemplate" or "Style" or "FrameworkTemplate"))
                { stats["xaml-template-names-skipped"] = stats.GetValueOrDefault("xaml-template-names-skipped") + 1; continue; }
                var nm = (string?)el.Attribute(x + "Name") ?? (string?)el.Attribute("Name");
                if (nm is not null && el != root) { sb.AppendLine($"        internal {TypeOf(el)} {nm};"); stats["xaml-fields"] = stats.GetValueOrDefault("xaml-fields") + 1; }
                foreach (var a in el.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.None && !a.Name.LocalName.Contains('.') && Regex.IsMatch(a.Value, @"^[A-Za-z_]\w*$") && methods.Contains(a.Value)))
                {
                    var target = el == root ? "this" : nm;
                    if (target is null) continue;
                    wire.AppendLine($"            {target}.{a.Name.LocalName} += this.{a.Value};");
                    stats["xaml-handlers"] = stats.GetValueOrDefault("xaml-handlers") + 1;
                }
            }
            var isApp = root.Name.LocalName == "Application";
            var code = $"namespace {nsName} {{ partial class {cname} : {baseType} {{\n        private bool _contentLoaded;\n{sb}        public void InitializeComponent() {{ _contentLoaded = true; }}\n        void __XamlWire() {{\n{wire}        }}\n"
                + (isApp ? $"        [System.STAThread] public static void Main() {{ var app = new {cname}(); app.InitializeComponent(); app.Run(); }}\n" : "") + "    } }";
            yield return ("<xaml:" + Path.GetFileName(f) + ">", code);
        }
    }

    // ---------------- Compilation の組み立て ----------------
    public static List<Built> BuildAll(SourceScope scope)
    {
        var projects = Directory.EnumerateFiles(scope.Dir, "*.csproj", SearchOption.AllDirectories).Where(f => !scope.IsExcluded(f)).OrderBy(f => f, StringComparer.Ordinal).Select(f => ReadProject(f)).ToList();
        var byPath = projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        // ProjectReference の順に並べる
        var order = new List<ProjectInfo>(); var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        void Visit(ProjectInfo p) { if (state.GetValueOrDefault(p.Path) != 0) return; state[p.Path] = 1; foreach (var r in p.ProjectRefs) if (byPath.TryGetValue(r, out var d)) Visit(d); state[p.Path] = 2; order.Add(p); }
        foreach (var p in projects) Visit(p);
        var built = new Dictionary<string, Built>(StringComparer.OrdinalIgnoreCase); var result = new List<Built>();
        Dictionary<string, string>? wpfIdx = null;
        // 主の TFM の後に、残りの TFM を「まだ出ていないファイル」だけのために組む（0.91A: #if のあるファイルは、別の側が有効になる TFM でもう一度読む）
        var filesOf = new Dictionary<ProjectInfo, List<string>>(ReferenceEqualityComparer.Instance);
        var runs = new List<(ProjectInfo P, List<string> Files, HashSet<string>? Only, HashSet<string> Branch)>();
        foreach (var p in order)
        {
            var files = filesOf[p] = CompileFiles(p, scope, p.Notes);
            runs.Add((p, files, null, []));
            var covered = files.ToHashSet();
            // #if のあるファイルごとの、もう読んだ形（有効な側の字句）。同じ形になる TFM では読み直さない
            var seen = p.OtherTfms.Count == 0 ? [] : files.Where(HasDirective).ToDictionary(f => f, f => new HashSet<string>(StringComparer.Ordinal) { ActiveText(f, p) });
            foreach (var t in p.OtherTfms)
            {
                var q = ReadProject(p.Path, t); var qf = CompileFiles(q, scope, q.Notes);
                var extra = qf.Where(f => !covered.Contains(f)).ToHashSet();
                var branch = qf.Where(f => seen.TryGetValue(f, out var forms) && forms.Add(ActiveText(f, q))).ToHashSet();
                foreach (var f in extra.Where(HasDirective)) seen[f] = new(StringComparer.Ordinal) { ActiveText(f, q) };
                if (extra.Count == 0 && branch.Count == 0) continue;
                covered.UnionWith(extra);
                if (branch.Count > 0) q.Notes.Add($"#if の別の側を読んだファイル {branch.Count} 件");
                runs.Add((q, qf, extra, branch));
            }
        }
        // フォルダの外のリンク（Compile Include="..\Shared\X.cs"）は、持ち主 1 つだけで数える: そのファイルをフォルダの中に持つプロジェクト、無ければ最初にリンクしたもの
        bool Inside(ProjectInfo p, string f) => f.StartsWith(p.Dir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        var home = order.SelectMany(p => filesOf[p].Where(f => Inside(p, f))).ToHashSet(); var linkedBy = new Dictionary<string, string>();
        foreach (var (p, files, only, branch) in runs)
        {
            var notes = new List<string>(p.Notes); var stats = new Dictionary<string, int>();
            var refs = FrameworkRefs(p, notes, r => byPath.GetValueOrDefault(r));
            var assets = AssetsRefs(p, notes);
            if (assets is null) { notes.Add("assets が無いので NuGet のキャッシュで代用"); assets = CacheRefs(p, notes, r => byPath.GetValueOrDefault(r)); }
            refs.AddRange(assets);
            // 同名のアセンブリは先のものを採る（実装アセンブリとパッケージの重複を避ける）
            var mrefs = Dedupe(refs).Select(Ref).ToList();
            // ProjectReference は推移的（A → B → C のとき C のアセンブリも A のコンパイルに渡る。SDK 形式の既定）
            var direct = new HashSet<string>(p.ProjectRefs, StringComparer.OrdinalIgnoreCase); var seenRef = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddRef(string r)
            {
                if (!seenRef.Add(r)) return;
                if (built.TryGetValue(r, out var b)) { mrefs.Add(b.Compilation.ToMetadataReference()); foreach (var r2 in b.Project.ProjectRefs) AddRef(r2); }
                else if (direct.Contains(r)) notes.Add($"ProjectReference を解決できない: {Path.GetFileName(r)}");
            }
            foreach (var r in p.ProjectRefs) AddRef(r);

            var parse = ParseOptions(p);
            var user = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parse, f)).ToList();
            // 別の側だけを読む木: 持ち主の決め方は Counted と同じ（リンクされたファイルは、主の TFM で数えたプロジェクトだけ）
            bool Mine(string f) => Inside(p, f) || (linkedBy.TryGetValue(f, out var by) && by == p.Path);
            bool Counted(string f) => only is not null && !only.Contains(f) ? false
                : Inside(p, f) || (!scope.Rel(f).StartsWith("..", StringComparison.Ordinal) && !scope.IsExcluded(f) && !home.Contains(f) && linkedBy.TryAdd(f, p.Path));
            var gen = new List<SyntaxTree>();

            var us = ImplicitUsings(p);
            if (us.Count > 0) gen.Add(CSharpSyntaxTree.ParseText(string.Join("\n", us.Select(n => $"global using global::{n};")), parse, "<implicit-usings>"));
            if (p.InternalsVisibleTo.Count > 0)
                gen.Add(CSharpSyntaxTree.ParseText(string.Join("\n", p.InternalsVisibleTo.Select(n => $"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"{n}\")]")), parse, "<ivt>"));
            if (p.Flag("UseWPF"))
            {
                wpfIdx ??= WpfTypeIndex(mrefs);
                var names = user.SelectMany(t => t.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>().Select(m => m.Identifier.Text));
                foreach (var (path, code) in XamlGenerated(p, scope, names, wpfIdx, stats)) gen.Add(CSharpSyntaxTree.ParseText(code, parse, path));
            }

            // Worker・Web の SDK は OutputType の既定が Exe（明示があればそれ）。トップレベルステートメントのプロジェクトで CS8805 になるのを避ける
            var outType = p.Props.GetValueOrDefault("OutputType", p.Sdk.Contains("Sdk.Worker") || p.Sdk.Contains("Sdk.Web") ? "Exe" : "Library");
            var options = new CSharpCompilationOptions(outType is "Exe" or "WinExe" ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: p.Enabled("Nullable") ? NullableContextOptions.Enable : NullableContextOptions.Disable, allowUnsafe: p.Flag("AllowUnsafeBlocks"));
            var comp = CSharpCompilation.Create(p.AssemblyName, user.Concat(gen), mrefs, options);
            var (nc, added, fail) = RunGenerators(p, comp, parse, notes);
            comp = nc; gen.AddRange(added);
            if (added.Count > 0) stats["generator-trees"] = added.Count;
            if (fail > 0) stats["generator-failures"] = fail;
            var b2 = new Built(p, comp, user.Where(t => Counted(t.FilePath)).ToList(), gen, notes, stats, user.Where(t => branch.Contains(t.FilePath) && Mine(t.FilePath)).ToList());
            built.TryAdd(p.Path, b2); result.Add(b2);   // ProjectReference の先は主の TFM
        }
        return result;
    }

    static CSharpParseOptions ParseOptions(ProjectInfo p)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: Symbols(p));
        return p.Props.TryGetValue("LangVersion", out var lv) && LanguageVersionFacts.TryParse(lv, out var lang) ? parse.WithLanguageVersion(lang) : parse;
    }

    static bool HasDirective(string f) => File.ReadLines(f).Any(l => l.TrimStart() is var t && t.StartsWith('#') && t[1..].TrimStart().StartsWith("if", StringComparison.Ordinal));

    /// <summary>この TFM で有効になる側の字句（無効な側は字句に出ない）。</summary>
    static string ActiveText(string f, ProjectInfo p) =>
        string.Join('\u0001', CSharpSyntaxTree.ParseText(File.ReadAllText(f), ParseOptions(p), f).GetRoot().DescendantTokens().Select(t => t.Text));

    // 同名のアセンブリは、版が最も高いものを採る（MSBuild の競合解決と同じ考え方）。同じ版なら先のもの
    static IEnumerable<string> Dedupe(IEnumerable<string> paths)
    {
        var best = new Dictionary<string, (string Path, Version Ver)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var n = Path.GetFileNameWithoutExtension(path);
            Version v;
            try { v = System.Reflection.AssemblyName.GetAssemblyName(path).Version ?? new Version(0, 0); } catch (Exception e) when (e is BadImageFormatException or IOException) { v = new Version(0, 0); }
            if (!best.TryGetValue(n, out var cur) || v > cur.Ver) best[n] = (path, v);
        }
        return best.Values.Select(x => x.Path);
    }

    // ソースジェネレーター: 参照パックに同梱の分析器（正規表現・LibraryImport・JSON・Logging など）を実行して、生成されたソースを足す
    sealed class Loader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }
        public System.Reflection.Assembly LoadFromPath(string fullPath) => System.Reflection.Assembly.LoadFrom(fullPath);
    }

    static (CSharpCompilation Comp, List<SyntaxTree> Added, int Failures) RunGenerators(ProjectInfo p, CSharpCompilation comp, CSharpParseOptions parse, List<string> notes)
    {
        var (major, _) = TfmParts(p.Tfm);
        if (IsNetStandard(p.Tfm)) return (comp, [], 0);   // 参照パックのジェネレーターは .NET だけのもの
        var pack = PickPack("Microsoft.NETCore.App.Ref", major, []);
        var dir = pack is null ? null : Path.Combine(pack, "analyzers", "dotnet", "cs");
        if (dir is null || !Directory.Exists(dir)) return (comp, [], 0);
        var gens = new List<ISourceGenerator>(); int fail = 0;
        foreach (var dll in Directory.GetFiles(dir, "*.dll"))
            try { gens.AddRange(new AnalyzerFileReference(dll, new Loader()).GetGenerators(LanguageNames.CSharp)); }
            catch (Exception e) { fail++; notes.Add($"ジェネレーターを読めない: {Path.GetFileName(dll)}: {e.GetType().Name}"); }
        var before = comp.SyntaxTrees.ToHashSet();
        var driver = CSharpGeneratorDriver.Create(gens, parseOptions: parse);
        driver.RunGeneratorsAndUpdateCompilation(comp, out var newComp, out var diags);
        foreach (var d in diags.Where(d => d.Severity == DiagnosticSeverity.Error)) { fail++; notes.Add($"ジェネレーターの失敗: {d.Id}"); }
        return ((CSharpCompilation)newComp, newComp.SyntaxTrees.Where(t => !before.Contains(t)).ToList(), fail);
    }

    static IEnumerable<string> Symbols(ProjectInfo p)
    {
        var l = IsNetStandard(p.Tfm) ? new List<string> { "TRACE", "DEBUG", "NETSTANDARD", p.Tfm.ToUpperInvariant().Replace('.', '_'), p.Tfm.ToUpperInvariant().Replace('.', '_') + "_OR_GREATER" }
            : new List<string> { "TRACE", "DEBUG", "NET", "NETCOREAPP" };
        var (major, _) = TfmParts(p.Tfm);
        for (int v = 5; v <= major; v++) l.Add($"NET{v}_0_OR_GREATER");
        if (major > 0) l.Add($"NET{major}_0");
        if (p.Tfm.Contains("-windows")) { l.Add("WINDOWS"); l.Add("WINDOWS7_0_OR_GREATER"); }
        if (p.Props.TryGetValue("DefineConstants", out var dc)) l.AddRange(dc.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(s => !s.StartsWith("$(")));
        return l;
    }
}
