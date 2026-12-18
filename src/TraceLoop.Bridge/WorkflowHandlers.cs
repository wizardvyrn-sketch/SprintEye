using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Bridge;

/// <summary>ワークフローの実行時の状態。いま開いている台帳（無ければ null）と、窓の機能・台帳が変わったときの知らせ先。</summary>
public sealed class WorkflowEnv
{
    /// <summary>いま開いている台帳のフォルダ。<c>wf.init</c> / <c>wf.open</c> で変わる。</summary>
    public string? LedgerDir { get; set; }
    public required IHostServices Host { get; init; }
    /// <summary>台帳が決まった（作った・開いた）ときに呼ぶ。窓は、この台帳に結び付いた要求（<see cref="AppHandlers"/>）を登録し直す。</summary>
    public required Action<string> OnLedger { get; init; }
    public TimeProvider? Clock { get; init; }
    public TraceLog? Log { get; init; }
    public string? User { get; init; }
    /// <summary>台帳の既定の置き場所の基準（%LOCALAPPDATA%）。自己検査・テストでは一時の場所にして、利用者のデータに触れない。</summary>
    public string? LocalAppData { get; init; }
}

/// <summary>
/// ワークフロー（spec 05 §5.9）の要求の実装。<c>trace init / prompt / import</c> と同じ Core の関数を通るので、画面と CLI で結果が食い違わない。
/// 台帳を書くのは <c>wf.init</c>・<c>wf.import</c> だけ（Command。1 操作 = 1 トランザクション）。<c>wf.check</c>・<c>wf.prompt</c> は何も書かない。
/// </summary>
public static class WorkflowHandlers
{
    const long MaxFileBytes = 8 * 1024 * 1024;

    public static void Register(Bridge b, WorkflowEnv env)
    {
        LedgerSession Session(string dir) => new(dir, env.Clock, userName: env.User is null ? null : () => env.User, log: env.Log);
        string Current() => env.LedgerDir ?? throw new BridgeException(Codes.NotFound, "台帳がまだありません。先にプロジェクトを作るか、台帳を開いてください");

        b.Register<Empty, WfState>("wf.state", Kind.Query, (_, _) => AppHandlers.Run(() => BuildState(env)));

        b.Register<WfInitRequest, WfLedgerResult>("wf.init", Kind.Command, (ctx, p) => AppHandlers.Run(() =>
        {
            ctx.PassCommitPoint();
            var rootPath = Path.GetFullPath(p.RootPath.Trim().Trim('"'));
            var name = string.IsNullOrWhiteSpace(p.RootName) ? "app" : p.RootName.Trim();
            var dir = LedgerInit.DefaultDir(p.System, env.LocalAppData);
            LedgerInit.Create(dir, p.System, [new InitRoot(name, rootPath, LedgerInit.DetectVcs(rootPath))], string.IsNullOrWhiteSpace(p.User) ? env.User ?? Environment.UserName : p.User.Trim());
            Switch(env, dir);
            return new WfLedgerResult { Ledger = dir, System = p.System.Trim() };
        }));

        b.Register<WfOpenRequest, WfLedgerResult>("wf.open", Kind.Command, (_, p) => AppHandlers.Run(() =>
        {
            var dir = Path.GetFullPath(p.Dir);
            if (!LedgerLocator.IsLedger(dir)) throw new BridgeException(Codes.NotFound, "台帳（ledger.yml のあるフォルダ）ではありません");
            var snap = LedgerStore.Load(dir);
            if (!snap.Loadable) throw new BridgeException(Codes.LedgerInvalid, "台帳を読めません（trace check で原因を確認してください）");
            Switch(env, dir);
            return new WfLedgerResult { Ledger = dir, System = snap.Config!.System };
        }));

        b.Register<WfPromptRequest, WfPromptResult>("wf.prompt", Kind.Query, (_, p) => AppHandlers.Run(() =>
        {
            if (!PromptTemplates.Kinds.Contains(p.Kind)) throw new BridgeException(Codes.InvalidPayload, "指示の種類が正しくありません", new { path = "$.kind" });
            var snap = LedgerStore.Load(Current());
            var cfg = snap.Config ?? throw new BridgeException(Codes.LedgerInvalid, "台帳を読めません");
            var root = cfg.Roots.FirstOrDefault()?.Name;
            var source = !string.IsNullOrWhiteSpace(p.Source) ? p.Source : root is not null && snap.Local?.Roots.TryGetValue(root, out var sp) == true ? sp : null;
            var outFile = string.IsNullOrWhiteSpace(p.OutFile) ? $"{root ?? "app"}-import.yml" : p.OutFile.Trim();
            var text = PromptTemplates.Render(p.Kind, new PromptValues
            {
                Project = cfg.System, Root = root, SourcePath = source, ManualFiles = [.. p.ManualFiles.Where(f => !string.IsNullOrWhiteSpace(f))],
                OutFile = outFile, Viewpoints = [.. p.Viewpoints.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())],
            });
            return new WfPromptResult { Text = text, FileName = p.Kind == "generate" ? "prompt-generate.txt" : "prompt-check.txt", OutFile = outFile };
        }));

        b.Register<WfCheckRequest, WfCheckResult>("wf.check", Kind.Query, (_, p) => AppHandlers.Run(() =>
        {
            var snap = LedgerStore.Load(Current());
            var (pkg, diags, name) = ReadFile(p.File, snap);
            return Describe(pkg, diags, name, snap, env);
        }));

        b.Register<WfImportRequest, WfImportResult>("wf.import", Kind.Command, (ctx, p) => AppHandlers.Run(() =>
        {
            var dir = Current();
            var snap = LedgerStore.Load(dir);
            var (pkg, diags, name) = ReadFile(p.File, snap);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (pkg is null || diags.Any(d => d.Severity == Severity.Error))
                throw new BridgeException(Codes.BadRequest, "取り込みファイルにエラーがあります。何も書きませんでした（検査の結果を確認してください）");
            ctx.PassCommitPoint();
            var res = ImportOps.Apply(Session(dir), pkg, name);
            env.Log?.Write(new ImportPackageEvent(LogFileName.Of(name), true, res.CreatedOf("機能"), res.CreatedOf("変更要求"), res.CreatedOf("アイテム"), res.CreatedOf("協議"), res.Skipped.Count, 0,
                diags.Count(d => d.Severity == Severity.Warning), sw.ElapsedMilliseconds, LogOutcome.Ok));
            return new WfImportResult { Created = [.. res.Created.Select(ToRef)], Skipped = [.. res.Skipped.Select(ToRef)] };
        }));

        // ---- 窓（ホスト）の機能 ----
        b.Register<HostPickFolderRequest, HostPathResult>("host.pick_folder", Kind.Query, async (ctx, p) => new HostPathResult { Path = await env.Host.PickFolderAsync(p.Purpose, ctx.Ct) });
        b.Register<HostPickFilesRequest, HostPathsResult>("host.pick_files", Kind.Query, async (ctx, p) => new HostPathsResult { Paths = [.. await env.Host.PickFilesAsync(p.Purpose, p.Multi, ctx.Ct)] });
        b.Register<HostCopyRequest, DoneResult>("host.copy", Kind.Query, async (ctx, p) => new DoneResult { Done = await env.Host.CopyTextAsync(p.Text, ctx.Ct) });
        b.Register<HostSaveRequest, HostPathResult>("host.save_text", Kind.Query, async (ctx, p) => new HostPathResult { Path = await env.Host.SaveTextAsync(p.SuggestedName, p.Text, ctx.Ct) });
    }

    static void Switch(WorkflowEnv env, string dir) { env.LedgerDir = dir; env.OnLedger(dir); }

    static WfRef ToRef(ImportedRef r) => new() { Kind = r.Kind, Key = r.Key, Id = r.Id, Label = r.Label };

    static WfState BuildState(WorkflowEnv env)
    {
        var ledgers = new List<WfLedgerRef>();
        var baseDir = LedgerLocator.DefaultBase(env.LocalAppData);
        if (Directory.Exists(baseDir))
            foreach (var d in Directory.EnumerateDirectories(baseDir).Where(LedgerLocator.IsLedger).OrderBy(x => x, StringComparer.Ordinal))
                ledgers.Add(new WfLedgerRef { Dir = d, System = LedgerStore.Load(d).Config?.System ?? Path.GetFileName(d) });
        if (env.LedgerDir is not { } dir)
            return new WfState { Roots = [], Ledgers = ledgers, Imported = new WfCounts { Features = 0, Changes = 0, Items = 0, Questions = 0 }, Features = 0, Changes = 0, Version = AppVersion() };
        var snap = LedgerStore.Load(dir);
        return new WfState
        {
            Ledger = dir, System = snap.Config?.System, Ledgers = ledgers, Features = snap.Features.Count, Changes = snap.ChangeRequests.Count, Version = AppVersion(),
            Roots = [.. (snap.Config?.Roots ?? []).Select(r =>
            {
                var path = snap.Local?.Roots.GetValueOrDefault(r.Name);
                return new WfRootInfo { Name = r.Name, Path = path, Reachable = path is not null && Directory.Exists(path) };
            })],
            Imported = new WfCounts
            {
                Features = snap.Features.Values.Count(f => f.ImportKey is not null), Changes = snap.ChangeRequests.Values.Count(c => c.ImportKey is not null),
                Items = snap.ChangeRequests.Values.SelectMany(c => c.Items).Count(i => i.ImportKey is not null), Questions = snap.Discussions.Values.Count(q => q.ImportKey is not null),
            },
        };
    }

    static string AppVersion() => typeof(WorkflowHandlers).Assembly.GetName().Version?.ToString(3) ?? "0";

    /// <summary>取り込みファイルを読む（形）。パスは窓のダイアログで選んだ絶対パス。大きすぎるファイルは読まない。</summary>
    static (ImportPackage? Pkg, List<Diag> Diags, string Name) ReadFile(string file, LedgerSnapshot snap)
    {
        if (!Path.IsPathFullyQualified(file)) throw new BridgeException(Codes.InvalidPayload, "ファイルは絶対パスで指定してください", new { path = "$.file" });
        var name = Path.GetFileName(file);
        if (!File.Exists(file)) throw new BridgeException(Codes.NotFound, "ファイルが見つかりません");
        if (new FileInfo(file).Length > MaxFileBytes) throw new BridgeException(Codes.TooLarge, "ファイルが大きすぎます（8 MB まで）");
        var diags = new List<Diag>();
        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new BridgeException(Codes.BadRequest, "ファイルを読めません（他のプログラムが使用中の可能性があります）"); }
        var pkg = ImportPackageReader.ReadBytes(bytes, name, diags);
        if (pkg is not null) diags.AddRange(ImportCheck.Run(pkg, name, ImportEnv.ForLedger(snap)));
        return (pkg, diags, name);
    }

    static WfCheckResult Describe(ImportPackage? pkg, List<Diag> diags, string name, LedgerSnapshot snap, WorkflowEnv env)
    {
        var errors = diags.Count(d => d.Severity == Severity.Error);
        var warnings = diags.Count(d => d.Severity == Severity.Warning);
        List<WfRef> created = [], skipped = [];
        if (pkg is not null && errors == 0)
        {
            var now = (env.Clock ?? AmbientClock.Default).GetLocalNow();
            var res = ImportOps.Build(snap, pkg, name, new OpContext("dryrun0", "dry-run", now));
            created = [.. res.Created.Select(ToRef)];
            skipped = [.. res.Skipped.Select(ToRef)];
        }
        env.Log?.Write(new ImportPackageEvent(LogFileName.Of(name), false, created.Count(r => r.Kind == "機能"), created.Count(r => r.Kind == "変更要求"), created.Count(r => r.Kind == "アイテム"),
            created.Count(r => r.Kind == "協議"), skipped.Count, errors, warnings, 0, errors > 0 ? LogOutcome.Error : LogOutcome.Ok));
        return new WfCheckResult
        {
            FileName = name, Errors = errors, Warnings = warnings, Created = created, Skipped = skipped, Importable = pkg is not null && errors == 0,
            Contents = pkg is null ? null : new WfCounts { Features = pkg.Features.Count, Changes = pkg.Changes.Count, Items = pkg.Changes.Sum(c => c.Items.Count), Questions = pkg.Questions.Count },
            Diags = [.. diags.OrderBy(d => d.Severity).ThenBy(d => d.Line).Select(d => new WfDiag
            {
                Severity = d.Severity switch { Severity.Error => "error", Severity.Warning => "warning", _ => "info" }, Code = d.Code, Path = d.Path, Line = d.Line, Message = d.Message,
            })],
        };
    }
}

/// <summary>何も選べない・コピーできない窓の機能（契約の生成・窓のないテスト用）。</summary>
public sealed class NullHostServices : IHostServices
{
    public Task<string?> PickFolderAsync(string purpose, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task<bool> CopyTextAsync(string text, CancellationToken ct) => Task.FromResult(false);
    public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct) => Task.FromResult<string?>(null);
}
