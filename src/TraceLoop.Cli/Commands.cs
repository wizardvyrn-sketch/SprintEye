using System.Diagnostics;
using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

static class Commands
{
    internal static (string? Dir, int Code) Open(string? flag, CmdCtx c)
    {
        var (dir, problem) = LedgerLocator.Resolve(flag, c.Env(LedgerLocator.EnvName), c.Cwd);
        if (dir is null) { c.Err.WriteLine(problem); return (null, TraceApp.Usage); }
        return (dir, TraceApp.Ok);
    }

    static string Mark(Severity s) => s switch { Severity.Error => "エラー", Severity.Warning => "警告  ", _ => "情報  " };

    public static int Check(string? ledgerFlag, string min, CmdCtx c)
    {
        var floor = min.ToLowerInvariant() switch { "error" => Severity.Error, "warning" => Severity.Warning, "info" => Severity.Info, _ => (Severity?)null };
        if (floor is null) { c.Err.WriteLine($"E_BAD_REQUEST: --min は error / warning / info のどれかです（{min}）"); return TraceApp.Usage; }
        var (dir, code) = Open(ledgerFlag, c);
        if (dir is null) return code;
        var sw = Stopwatch.StartNew();

        // 前回の書き込みが途中で終わっていれば、先に終わらせる（spec 03 §3.6.13。復旧は次の書き込み・起動時・check・diag が行う）
        var recovery = "";
        if (Directory.Exists(Path.Combine(dir, "journal")))
            try
            {
                var n = new LedgerFileStore(dir) { Log = c.Log }.Recover();
                if (n > 0) recovery = $"復旧: 前回の書き込みの途中の記録 {n} 件を処理しました（確定済みは反映、未確定は破棄）";
            }
            catch (LedgerException e) { recovery = $"復旧できませんでした: {e.Message}"; }

        var snap = LedgerStore.Load(dir);
        var diags = LedgerValidator.Check(snap);
        if (recovery.Length > 0) c.Out.WriteLine(recovery);
        c.Out.WriteLine($"台帳: {dir}" + (snap.Config is { } cfg ? $"（system: {cfg.System}、schema {cfg.Schema}、root {cfg.Roots.Count}）" : ""));
        foreach (var d in diags.Where(d => d.Severity <= floor))
            c.Out.WriteLine($"{Mark(d.Severity)} {d.Code,-22} {d.Where}{(d.Path.Length > 0 ? "  " + d.Path : "")}: {d.Message}");

        int errors = diags.Count(d => d.Severity == Severity.Error), warnings = diags.Count(d => d.Severity == Severity.Warning), infos = diags.Count(d => d.Severity == Severity.Info);
        c.Out.WriteLine($"検査: エラー {errors}・警告 {warnings}・情報 {infos}（機能 {snap.Features.Count}・検査事項 {snap.TestItems.Count}・変更要求 {snap.ChangeRequests.Count}・協議事項 {snap.Discussions.Count}）");
        c.Log.Write(new CheckRunEvent(diags.GroupBy(d => d.Code).ToDictionary(g => g.Key, g => (long)g.Count()), sw.ElapsedMilliseconds));
        return errors > 0 ? TraceApp.CheckFailed : TraceApp.Ok;
    }

    /// <summary>1 つの root の逆解析（C# のみ）。前回と同じソースの版なら飛ばす。結果は最新の 1 回の分だけを保存する。</summary>
    static void Reverse(CmdCtx c, LedgerIndex index, RootConfig root, string path, bool force, RootScanResult scanned)
    {
        var name = LogRootName.From(root.Name);
        var sw = Stopwatch.StartNew();
        if (!root.Lang.Contains(Lang.CSharp))
        {
            c.Out.WriteLine($"  解析: この root の言語（{string.Join("・", root.Lang.Select(Jp.Name))}）の解析部品はまだありません（C# のみ）");
            c.Log.Write(new ScanDoneEvent(name, scanned.Files, scanned.Bytes, scanned.Ms, LogOutcome.Ok));
            return;
        }
        var tree = CSharpAnalyzer.SourceTree(path, root.Exclude);
        if (!force && index.GetAnalysisState(root.Name) is { } st && st.Tree == tree && st.AnalyzerId == CSharpAnalyzer.Id && st.AnalyzerVersion == CSharpAnalyzer.Version)
        {
            c.Out.WriteLine($"  解析: ソースの版が前回と同じなので飛ばしました（記号 {st.Symbols}・入力の品質 {st.LevelLabel}・{st.At}）");
            c.Log.Write(new ScanDoneEvent(name, scanned.Files, scanned.Bytes, sw.ElapsedMilliseconds, LogOutcome.Ok, new ScanAnalysis(st.Symbols, st.Calls, st.Unresolved, LevelOf(st.Level), true)));
            return;
        }
        c.Log.Write(new ScanStartEvent(name));
        var r = CSharpAnalyzer.Analyze(root.Name, path, root.Exclude, Jp.Name(root.Scm));
        index.StoreAnalysis(r, c.Clock.GetLocalNow(), sw.ElapsedMilliseconds);
        var cert = r.Calls.Count(x => x.Certainty == "確実");
        c.Out.WriteLine($"  解析: 記号 {r.Symbols.Count}・入口 {r.Entries.Count}・呼び出し {r.Calls.Count}（確実 {cert}・推定 {r.Calls.Count - cert}）・データ {r.Data.Count}・分岐 {r.Branches.Count}・入力の品質 {(r.Symbols.Count == 0 ? AnalysisResult.NoTarget : r.Input.Level)}（未解決 {r.Input.UnresolvedCalls}/{r.Input.Calls}）  {sw.ElapsedMilliseconds} ms");
        if (r.Symbols.Count == 0) c.Out.WriteLine("  注意: 解析できる C# の関数・型がありません。関数の解析（洗い出し・照合の部品）は C# だけです。ほかの言語の変更は、照合では「判断できない」になります");
        if (r.Input.Level != AnalysisResult.Good)
        {
            c.Out.WriteLine($"  警告: 解析の入力の品質が「{r.Input.Level}」です。洗い出しの結果に取りこぼしが出る可能性があります。再現できなかった入力:");
            foreach (var n in r.Input.Projects.SelectMany(p => p.Notes.Select(x => $"{p.Name}: {x}")).Take(8)) c.Out.WriteLine($"    {n}");
            foreach (var p in r.Input.Projects.Where(p => p.Errors.Count > 0).Take(5)) c.Out.WriteLine($"    {p.Name}: コンパイラのエラー {p.Errors.Values.Sum()} 件（{string.Join("・", p.Errors.OrderByDescending(e => e.Value).Take(3).Select(e => $"{e.Key}×{e.Value}"))}）");
        }
        c.Log.Write(new ScanDoneEvent(name, scanned.Files, scanned.Bytes, sw.ElapsedMilliseconds, LogOutcome.Ok, new ScanAnalysis(r.Symbols.Count, r.Input.Calls, r.Input.UnresolvedCalls, LevelOf(r.Input.Level), false)));
    }

    static LogInputLevel LevelOf(string level) => level switch { AnalysisResult.Good => LogInputLevel.Good, AnalysisResult.Degraded => LogInputLevel.Degraded, _ => LogInputLevel.Poor };

    static string Size(long b) => b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:0.#} KB" : $"{b / 1024.0 / 1024:0.#} MB";

    public static int Scan(string? ledgerFlag, bool rebuild, bool reverse, CmdCtx c)
    {
        var (dir, code) = Open(ledgerFlag, c);
        if (dir is null) return code;
        var snap = LedgerStore.Load(dir);
        c.Out.WriteLine($"台帳: {dir}");
        if (snap.NewerSchema) { c.Out.WriteLine("  この台帳の schema はこのツールより新しいため、読み取り専用です。索引は作りません"); return TraceApp.Ok; }
        if (snap.Config is not { } cfg) { c.Err.WriteLine("E_LEDGER_INVALID: ledger.yml を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }

        // ---- 索引（YAML の索引。作り直せる控え）----
        var index = new LedgerIndex(dir);
        RefreshResult r;
        try { r = index.Refresh(rebuild, c.Log); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            c.Err.WriteLine($"E_INTERNAL: 索引を更新できませんでした（{e.GetType().Name}）。`trace scan --rebuild` で作り直せます");
            return TraceApp.Internal;
        }
        var st = index.Stats();
        c.Out.WriteLine("索引: " + r.Action switch
        {
            IndexAction.None => "変化なし",
            IndexAction.Refresh => $"更新（変更 {r.Changed}・追加 {r.Added}・削除 {r.Removed}）",
            _ => $"作り直し（{r.Reason}）: {r.Added} ファイルを取り込み",
        } + $"  {r.Ms} ms");
        c.Out.WriteLine($"  YAML {st.Files} ファイル（読めない {st.Unreadable}）・記録 {st.Entities} 件・つながり {st.Links} 件・DB {Size(st.DbBytes)}");

        // ---- root のソースの場所と、言語ごとのファイル数 ----
        int unreachable = 0;
        foreach (var rootCfg in cfg.Roots)
        {
            var root = rootCfg;
            var path = snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path;
            c.Log.Write(new ScanStartEvent(LogRootName.From(root.Name)));
            if (root.Scm == Vcs.Git && path is not null && Directory.Exists(path))
            {
                // git の無視の指定（.gitignore 等）に当たるものは解析しない（I）。数と、読めなかった理由は必ず出す
                var ig = GitIgnore.Extra(path, root.Exclude);
                if (ig.Globs.Count > 0) c.Out.WriteLine($"  git の無視の指定で解析から除外: {ig.Globs.Count} 件（例 {string.Join("・", ig.Globs.Take(3))}）");
                if (ig.Note is not null) c.Out.WriteLine($"  注意: {ig.Note}");
                root = root with { Exclude = [.. root.Exclude, .. ig.Globs] };
            }
            var res = RootScanner.Scan(root, path);
            if (!reverse || !res.Reachable) c.Log.Write(new ScanDoneEvent(LogRootName.From(root.Name), res.Files, res.Bytes, res.Ms, res.Reachable ? LogOutcome.Ok : LogOutcome.Error));
            index.RecordScan(root.Name, res.Files, res.Bytes, res.Ms, res.Reachable, c.Clock.GetLocalNow());
            if (!res.Reachable)
            {
                unreachable++;
                c.Out.WriteLine($"root {root.Name}: {(path is null ? "パス未設定（local.yml の roots に書く）" : "見つからない")}");
                c.Err.WriteLine($"E_ROOT_UNREACHABLE: root {root.Name} のソースの場所に届きません");
                continue;
            }
            var langs = res.ByLanguage.Count == 0 ? "対象のファイルなし" : string.Join("・", res.ByLanguage.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value} ファイル"));
            c.Out.WriteLine($"root {root.Name}: 到達できる・{langs}（{Size(res.Bytes)}、{res.Ms} ms）");
            if (res.Others is { Count: > 0 } ot)
                c.Out.WriteLine($"  解析の設定に入っていない言語のファイル: {string.Join("・", ot.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key} {x.Value}"))}");
            if (reverse) Reverse(c, index, root, path!, rebuild, res);
        }
        if (!reverse) c.Out.WriteLine("  ※ ソースの解析（記号・呼び出し・データ）は `trace scan --reverse`");
        return unreachable > 0 ? TraceApp.CheckFailed : TraceApp.Ok;
    }

    public static int CrNew(string? ledgerFlag, string title, string? from, string? background, CmdCtx c)
    {
        var (dir, code) = Open(ledgerFlag, c);
        if (dir is null) return code;
        try
        {
            var cr = LedgerOps.RegisterChangeRequest(c.Session(dir), title, background, from);
            c.Out.WriteLine($"登録しました: {cr.Id}（{Jp.Name(cr.Status)}）{(from is null ? "" : $"  起点: {from}")}");
            c.Out.WriteLine($"  ファイル: changes/{cr.Id}.yml");
            c.Out.WriteLine("  ※ 関連事項の洗い出しは未実装です（MVP 順 2。`trace impact`）");
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e)
        {
            c.Err.WriteLine($"{e.Code}: {e.Message}");
            return TraceApp.Usage;
        }
        catch (LedgerException e)
        {
            c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}");
            return TraceApp.WriteFailed;
        }
    }

    public static int Config(string? ledgerFlag, CmdCtx c)
    {
        var (dir, code) = Open(ledgerFlag, c);
        if (dir is null) return code;
        var snap = LedgerStore.Load(dir);
        var output = c.Out;
        output.WriteLine($"台帳: {dir}");
        if (snap.NewerSchema) { output.WriteLine("  この台帳の schema はこのツールより新しいため、読み取り専用です（ツールを更新してください）"); return TraceApp.Ok; }
        if (snap.Config is not { } cfg)
        {
            output.WriteLine("  ledger.yml を読めません。`trace check` で原因を確認してください");
            return TraceApp.Usage;
        }
        output.WriteLine($"  system: {cfg.System}  mode: {Jp.Name(cfg.Mode)}  schema: {cfg.Schema}  ツールの対応 schema: {LedgerStore.SupportedSchema}");
        output.WriteLine($"  利用者: {snap.Local?.UserName ?? "（未設定。local.yml の user.name）"}");
        output.WriteLine("  root:");
        foreach (var r in cfg.Roots)
        {
            var (path, from) = snap.Local is { } l && l.Roots.TryGetValue(r.Name, out var lp) ? (lp, "local.yml")
                : r.Path is not null ? (r.Path, "ledger.yml") : (null, "");
            var exists = path is null ? "パス未設定（local.yml の roots に書く）" : Directory.Exists(path) ? "あり" : "見つからない";
            output.WriteLine($"    {r.Name}: scm={Jp.Name(r.Scm)}  lang={(r.Lang.Count == 0 ? "-" : string.Join(",", r.Lang.Select(Jp.Name)))}  パス={(path is null ? "-" : $"{path}（{from}）")}  {exists}");
        }
        if (cfg.Prefixes.Count > 0) output.WriteLine($"  足した接頭辞: {string.Join("、", cfg.Prefixes.Select(p => $"{p.Key}={p.Value}"))}");
        output.WriteLine("外部への登録・送信（何も設定しなければ何も外に出ない。spec 02 §2.3）:");
        output.WriteLine("  台帳の Git/SVN への登録: OFF");
        output.WriteLine("  PR・Issue への書き込み: OFF");
        output.WriteLine("  AI 補助: OFF");
        output.WriteLine("  利用状況の送信: なし（常に送らない）");
        output.WriteLine("  ※ 外へ出す設定の項目はまだありません（実装するときにここへ出します）");
        return TraceApp.Ok;
    }
}
