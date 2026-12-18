using System.Diagnostics;
using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace import / init / prompt</c>（spec 04 §4.7）。別の Claude や人が作った取り込みファイルを検査し（<c>--check</c>＝<c>--dry-run</c>。台帳がなくても検査できる）、
/// 台帳に取り込む。<c>trace init</c> は台帳を作り、<c>trace prompt</c> は別の Claude に渡す指示（作成用・点検用）を出す。
/// </summary>
static class ImportCommand
{
    static string Mark(Severity s) => s switch { Severity.Error => "エラー", Severity.Warning => "警告  ", _ => "情報  " };

    static Dictionary<string, string>? ParseSources(string[] specs, CmdCtx c)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in specs)
        {
            var r = LedgerInit.ParseRoot(s, out var problem);
            if (r is null) { c.Err.WriteLine($"E_BAD_REQUEST: --source は 名前=フォルダ の形です（{s}）"); return null; }
            map[r.Value.Name] = Path.GetFullPath(r.Value.Path, c.Cwd);
        }
        return map;
    }

    public static int Run(string? ledgerFlag, string file, bool dryRun, string[] sources, CmdCtx c)
    {
        var sw = Stopwatch.StartNew();
        var full = Path.GetFullPath(file, c.Cwd);
        if (!File.Exists(full)) { c.Err.WriteLine($"E_BAD_REQUEST: 取り込みファイルが見つかりません: {file}"); return TraceApp.Usage; }
        var fileName = Path.GetFileName(full);
        var extra = ParseSources(sources, c);
        if (extra is null) return TraceApp.Usage;

        // ---- 読む（形） ----
        var diags = new List<Diag>();
        ImportPackage? pkg = null;
        try { pkg = ImportPackageReader.ReadBytes(File.ReadAllBytes(full), fileName, diags); }
        catch (IOException e) { c.Err.WriteLine($"E_BAD_REQUEST: 取り込みファイルを読めません: {e.Message}"); return TraceApp.Usage; }

        // ---- 台帳（なくても --check はできる） ----
        string? dir = null;
        LedgerSnapshot? snap = null;
        var (found, problem) = LedgerLocator.Resolve(ledgerFlag, c.Env(LedgerLocator.EnvName), c.Cwd);
        if (found is not null) { dir = found; snap = LedgerStore.Load(dir); }
        else if (!dryRun || !string.IsNullOrWhiteSpace(ledgerFlag) || !string.IsNullOrWhiteSpace(c.Env(LedgerLocator.EnvName))) { c.Err.WriteLine(problem); return TraceApp.Usage; }   // 検査だけは台帳がなくてもできる。ただし指定した台帳が開けないときは黙って切り替えない

        if (snap is not null && !snap.Loadable) { c.Err.WriteLine("E_LEDGER_INVALID: 台帳を読めないため取り込めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }

        // ---- 検査（意味） ----
        if (pkg is not null) diags.AddRange(ImportCheck.Run(pkg, fileName, snap is null ? new ImportEnv { RootPaths = extra } : ImportEnv.ForLedger(snap, extra)));
        int errors = diags.Count(d => d.Severity == Severity.Error), warnings = diags.Count(d => d.Severity == Severity.Warning);
        c.Out.WriteLine($"取り込みファイル: {fileName}（{(snap is null ? "台帳なしの検査" : $"台帳 {snap.Config?.System}")}）");
        foreach (var d in diags.OrderBy(d => d.Severity).ThenBy(d => d.Line))
            c.Out.WriteLine($"{Mark(d.Severity)} {d.Code,-18} {(d.Line > 0 ? $"{d.File}:{d.Line}" : d.File)}{(d.Path.Length > 0 ? "  " + d.Path : "")}: {d.Message}");
        if (pkg is null || errors > 0)
        {
            c.Out.WriteLine($"検査: エラー {errors}・警告 {warnings}。取り込めません（何も書いていません）");
            c.Log.Write(new ImportPackageEvent(LogFileName.Of(fileName), false, 0, 0, 0, 0, 0, errors, warnings, sw.ElapsedMilliseconds, LogOutcome.Error));
            return TraceApp.CheckFailed;
        }

        var items = pkg.Changes.Sum(x => x.Items.Count);
        var counts = $"機能 {pkg.Features.Count}・変更要求 {pkg.Changes.Count}・アイテム {items}・協議 {pkg.Questions.Count}";
        if (snap is null)
        {
            c.Out.WriteLine($"検査: エラー 0・警告 {warnings}（{counts}）。形・参照・ソースとの照合に問題はありません。台帳に取り込むには `trace import` を台帳のある PC で実行してください");
            c.Log.Write(new ImportPackageEvent(LogFileName.Of(fileName), false, pkg.Features.Count, pkg.Changes.Count, items, pkg.Questions.Count, 0, 0, warnings, sw.ElapsedMilliseconds, LogOutcome.Ok));
            return TraceApp.Ok;
        }

        // ---- 予行 / 取り込み ----
        try
        {
            ImportResult res;
            if (dryRun) res = ImportOps.Build(snap, pkg, fileName, new OpContext("dryrun0", "dry-run", c.Clock.GetLocalNow()));
            else res = ImportOps.Apply(c.Session(dir!), pkg, fileName, extra);
            Report(c, res, dryRun, counts, warnings);
            c.Log.Write(new ImportPackageEvent(LogFileName.Of(fileName), !dryRun, res.CreatedOf("機能"), res.CreatedOf("変更要求"), res.CreatedOf("アイテム"), res.CreatedOf("協議"), res.Skipped.Count, 0, warnings, sw.ElapsedMilliseconds, LogOutcome.Ok));
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    static void Report(CmdCtx c, ImportResult res, bool dryRun, string counts, int warnings)
    {
        var madeText = $"機能 {res.CreatedOf("機能")}・変更要求 {res.CreatedOf("変更要求")}・アイテム {res.CreatedOf("アイテム")}・協議 {res.CreatedOf("協議")}";
        if (res.Created.Count == 0) c.Out.WriteLine(dryRun ? $"取り込みの予行（何も書いていません）: 新しく取り込むものはありません（ファイルの内容: {counts}）" : $"取り込み済みで、新しく取り込むものはありません（ファイルの内容: {counts}）");
        else c.Out.WriteLine(dryRun ? $"取り込みの予行（何も書いていません）: 新規 {madeText}（ファイルの内容: {counts}）" : $"取り込みました: 新規 {madeText}（ファイルの内容: {counts}）");
        foreach (var kind in new[] { "機能", "変更要求", "アイテム", "協議" })
        {
            var made = res.Created.Where(x => x.Kind == kind).ToList();
            var skip = res.Skipped.Where(x => x.Kind == kind).ToList();
            if (made.Count == 0 && skip.Count == 0) continue;
            c.Out.WriteLine($"  {kind}: 新規 {made.Count}・すでにあって飛ばした {skip.Count}");
            foreach (var m in made.Take(30)) c.Out.WriteLine($"    + {m.Id}  {m.Key}  {Cut(m.Label)}");
            if (made.Count > 30) c.Out.WriteLine($"    + ほか {made.Count - 30} 件");
        }
        if (res.Skipped.Count > 0) c.Out.WriteLine("  ※ 同じ key の記録は台帳側を優先して上書きしません（台帳で直した内容を守るため）");
        if (!dryRun) c.Out.WriteLine("  取り込んだ記録は下書きです（履歴の cause は「取り込み」）。画面か `trace check` で確かめ、状態・協議の決定は人が付けます");
        else if (warnings > 0) c.Out.WriteLine($"  警告 {warnings} 件は取り込みを止めません。内容を確かめてから `trace import` を実行してください");
    }

    static string Cut(string s) => s.Length <= 60 ? s : s[..60] + "…";

    // ---- trace init ----
    public static int Init(string? ledgerFlag, string? system, string[] rootSpecs, string? user, CmdCtx c)
    {
        if (string.IsNullOrWhiteSpace(system)) { c.Err.WriteLine("E_BAD_REQUEST: --system（システムの名前）を指定してください"); return TraceApp.Usage; }
        var roots = new List<InitRoot>();
        foreach (var spec in rootSpecs)
        {
            var r = LedgerInit.ParseRoot(spec, out var problem);
            if (r is null) { c.Err.WriteLine($"E_BAD_REQUEST: {problem}"); return TraceApp.Usage; }
            var path = Path.GetFullPath(r.Value.Path, c.Cwd);
            roots.Add(new InitRoot(r.Value.Name, path, LedgerInit.DetectVcs(path)));
        }
        var dir = string.IsNullOrWhiteSpace(ledgerFlag) ? LedgerInit.DefaultDir(system) : Path.GetFullPath(ledgerFlag, c.Cwd);
        try
        {
            var made = LedgerInit.Create(dir, system, roots, user ?? c.Env(CmdCtx.UserEnv) ?? Environment.UserName);
            c.Out.WriteLine($"台帳を作りました: {made}");
            foreach (var r in roots) c.Out.WriteLine($"  root {r.Name}: {r.Path}（構成管理: {Jp.Name(r.Scm)}。ソースには何も書きません）");
            c.Out.WriteLine("次の手順:");
            c.Out.WriteLine($"  1. 別の Claude に渡す指示を出す:  trace prompt generate --ledger \"{made}\"");
            c.Out.WriteLine($"  2. できたファイルを検査:        trace import <ファイル> --check --ledger \"{made}\"");
            c.Out.WriteLine($"  3. 取り込む:                    trace import <ファイル> --ledger \"{made}\"");
            c.Out.WriteLine($"  4. 画面で見る:                  TraceLoop.exe open --ledger \"{made}\"");
            c.Out.WriteLine($"  （毎回 --ledger を付けないなら、環境変数 {LedgerLocator.EnvName} に台帳のフォルダを設定。既定の場所に 1 つだけなら省略できます）");
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerInvalidException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.WriteFailed; }
        catch (IOException e) { c.Err.WriteLine($"E_BAD_REQUEST: 台帳を作れません: {e.Message}"); return TraceApp.Usage; }
        catch (UnauthorizedAccessException e) { c.Err.WriteLine($"E_BAD_REQUEST: 台帳を作る場所に書き込めません: {e.Message}"); return TraceApp.Usage; }
    }

    // ---- trace prompt ----
    public static int Prompt(string? ledgerFlag, string kind, string? project, string? root, string? source, string[] manual, string? outFile, string[] viewpoints, string? save, CmdCtx c)
    {
        if (!PromptTemplates.Kinds.Contains(kind)) { c.Err.WriteLine($"E_BAD_REQUEST: 指示の種類は {string.Join(" / ", PromptTemplates.Kinds)} のどれかです（{kind}）"); return TraceApp.Usage; }
        // 台帳があれば、システム名・root・ソースの場所は台帳から補う（--project / --root / --source を省略できる）
        var (dir, _) = LedgerLocator.Resolve(ledgerFlag, c.Env(LedgerLocator.EnvName), c.Cwd);
        if (dir is not null)
        {
            var snap = LedgerStore.Load(dir);
            project ??= snap.Config?.System;
            root ??= snap.Config?.Roots.FirstOrDefault()?.Name;
            if (source is null && root is not null && snap.Local?.Roots.TryGetValue(root, out var p) == true) source = p;
        }
        var text = PromptTemplates.Render(kind, new PromptValues { Project = project, Root = root, SourcePath = source, ManualFiles = manual, OutFile = outFile, Viewpoints = viewpoints });
        if (string.IsNullOrWhiteSpace(save)) { c.Out.WriteLine(text); return TraceApp.Ok; }
        // PowerShell 5.1 の「>」は、UTF-8 の出力を文字化けさせたうえで UTF-16 で保存する。指示が壊れて相手に渡らないよう、UTF-8（BOM なし）で直接保存できるようにする
        try
        {
            var path = Path.GetFullPath(save, c.Cwd);
            File.WriteAllText(path, text + "\n", new System.Text.UTF8Encoding(false));
            c.Out.WriteLine($"指示を保存しました（UTF-8）: {path}");
            return TraceApp.Ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { c.Err.WriteLine($"E_BAD_REQUEST: 保存できません: {e.Message}"); return TraceApp.Usage; }
    }
}
