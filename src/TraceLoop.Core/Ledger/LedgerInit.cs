using System.Text.RegularExpressions;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>初期化する台帳の root（名前・ソースの場所・構成管理）。</summary>
public sealed record InitRoot(string Name, string Path, Vcs Scm);

/// <summary>
/// 台帳の初期化（<c>trace init</c>）。台帳のフォルダを作り、<c>ledger.yml</c>（共有してよい設定）と <c>local.yml</c>（この PC のパス・利用者名）を書く。
/// 台帳のフォルダが空でないとき（すでに何かあるとき）は何もせず断る。ソースの場所は<b>読むだけ</b>で、ソースのフォルダには何も書かない。
/// </summary>
public static class LedgerInit
{
    static readonly Regex NameForm = new(@"^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.Compiled);
    static readonly string[] DefaultExclude = ["**/bin/**", "**/obj/**", "**/.vs/**", "**/node_modules/**", "**/packages/**"];

    /// <summary>既定の置き場所の台帳フォルダ（<c>%LOCALAPPDATA%/TraceLoop/ledgers/&lt;system&gt;</c>）。フォルダ名に使えない文字は <c>_</c> にする。</summary>
    public static string DefaultDir(string system, string? localAppData = null)
    {
        var safe = Regex.Replace(system.Trim(), @"[\\/:*?""<>|\s]+", "_");
        return Path.Combine(LedgerLocator.DefaultBase(localAppData), safe);
    }

    /// <summary>ソースのフォルダに <c>.git</c> があれば git、なければ none（構成管理なし）。</summary>
    public static Vcs DetectVcs(string path) => Directory.Exists(System.IO.Path.Combine(path, ".git")) || File.Exists(System.IO.Path.Combine(path, ".git")) ? Vcs.Git : Vcs.None;

    public static (bool Ok, string Name, string Path)? ParseRoot(string spec, out string? problem)
    {
        problem = null;
        var i = spec.IndexOf('=');
        if (i <= 0 || i == spec.Length - 1) { problem = $"root は 名前=フォルダ の形で指定してください（例 app=C:\\src\\MyApp）: {spec}"; return null; }
        return (true, spec[..i].Trim(), spec[(i + 1)..].Trim().Trim('"'));
    }

    /// <returns>作った台帳のフォルダ。問題があれば <see cref="LedgerRequestException"/>（何も作らない）。</returns>
    public static string Create(string dir, string system, IReadOnlyList<InitRoot> roots, string? userName)
    {
        if (string.IsNullOrWhiteSpace(system)) throw new LedgerRequestException("system（システムの名前）を指定してください（--system）");
        if (roots.Count == 0) throw new LedgerRequestException("root（ソースの場所）を 1 つ以上指定してください（--root 名前=フォルダ）");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in roots)
        {
            if (!NameForm.IsMatch(r.Name)) throw new LedgerRequestException($"root の名前は小文字の英数字・「_」「-」で 32 文字までにしてください（{r.Name}）");
            if (!seen.Add(r.Name)) throw new LedgerRequestException($"root の名前が重なっています: {r.Name}");
            if (!Directory.Exists(r.Path)) throw new LedgerRequestException($"root '{r.Name}' のフォルダが見つかりません: {r.Path}");
        }
        var full = System.IO.Path.GetFullPath(dir);
        if (LedgerLocator.IsLedger(full)) throw new LedgerRequestException($"すでに台帳があります（何も変えていません）: {full}");
        if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
            throw new LedgerRequestException($"フォルダが空ではないため、台帳を作りません（空のフォルダか、まだ無いフォルダを指定してください）: {full}");
        foreach (var r in roots)
            if (IsInside(full, System.IO.Path.GetFullPath(r.Path))) throw new LedgerRequestException($"台帳のフォルダをソースの中に置かないでください（ソースの構成管理に混ざります）: {full}");

        try { Write(full, system, roots, userName); }
        catch
        {
            // 作りかけを残さない（このフォルダはここで作った、または空だったものだけ。上で空であることを確かめている）
            try { Directory.Delete(full, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return full;
    }

    static void Write(string full, string system, IReadOnlyList<InitRoot> roots, string? userName)
    {
        Directory.CreateDirectory(full);
        foreach (var sub in new[] { "features", "tests", "changes", "discussions" }) Directory.CreateDirectory(System.IO.Path.Combine(full, sub));

        var cfg = new YBuilder().Int("schema", LedgerStore.SupportedSchema).Str("system", system.Trim()).Str("mode", Jp.Name(LedgerMode.Solo))
            .List("roots", roots, r => new YBuilder().Str("name", r.Name).Enum("scm", r.Scm).StrList("lang", [Jp.Name(Lang.CSharp)]).StrList("exclude", DefaultExclude).Build()).Build();
        File.WriteAllText(System.IO.Path.Combine(full, "ledger.yml"), "# 台帳の設定（共有してよい内容だけ。PC 固有のパスは local.yml）\n" + YamlCodec.Write(cfg), new System.Text.UTF8Encoding(false));

        var rootsMap = new YMap();
        foreach (var r in roots) rootsMap.Add(r.Name, YScalar.Str(System.IO.Path.GetFullPath(r.Path)));
        var local = new YBuilder();
        if (!string.IsNullOrWhiteSpace(userName)) local.Node("user", new YBuilder().Str("name", userName.Trim()).Build());
        local.Node("roots", rootsMap);
        File.WriteAllText(System.IO.Path.Combine(full, "local.yml"), "# この PC だけの設定（共有しない）。root のソースの場所と、記録の更新者名\n" + YamlCodec.Write(local.Build()), new System.Text.UTF8Encoding(false));

        var snap = LedgerStore.Load(full);
        var errors = LedgerValidator.Check(snap).Where(d => d.Severity == Severity.Error).ToList();
        if (errors.Count > 0) throw new LedgerInvalidException($"作った台帳が検査に通りません（{errors[0].Message}）", errors);
    }

    /// <summary><paramref name="inner"/> が <paramref name="outer"/> の中（同じ場所を含む）にあるか。</summary>
    static bool IsInside(string inner, string outer)
    {
        var i = inner.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        var o = outer.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar;
        return i.StartsWith(o, StringComparison.OrdinalIgnoreCase);
    }
}
