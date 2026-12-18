using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>
/// 診断（<c>trace diag</c>、spec 08 §8.3）。版・台帳・root の到達性・ロックと書き込みの残り・ログの容量を調べる。
/// <b>実データの中身は出さない</b>（件数・名前・状態だけ）。<c>--bundle</c> は問い合わせ用の zip（診断 + 直近のログ。送るのは利用者。ツールは送らない）。
/// </summary>
static class DiagCommand
{
    public static string AppVersion()
    {
        var v = typeof(DiagCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        var plus = v.IndexOf('+');
        return plus >= 0 ? v[..plus] : v;
    }

    public static LogOs CurrentOs() =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? LogOs.Windows
        : RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? LogOs.Linux
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? LogOs.Macos : LogOs.Other;

    sealed record Item(string Key, string Label, bool? Ok, string Detail);

    static string Size(long b) => FormatBytes(b);

    static string FormatBytes(long b) => b < 1024 ? $"{b} B" : b < 1024 * 1024 ? $"{b / 1024.0:0.#} KB" : $"{b / 1024.0 / 1024:0.#} MB";

    public static int Run(string? ledgerFlag, string? bundle, CmdCtx c)
    {
        var items = new List<Item>
        {
            new("version", "版", true, $"trace {AppVersion()}・.NET {Environment.Version}・{RuntimeInformation.OSDescription}"),
        };

        var (dir, problem) = LedgerLocator.Resolve(ledgerFlag, c.Env(LedgerLocator.EnvName), c.Cwd);
        if (dir is null)
        {
            items.Add(new("ledger", "台帳", false, problem ?? "見つかりません"));
        }
        else
        {
            var snap = LedgerStore.Load(dir);
            var diags = LedgerValidator.Check(snap);
            int errors = diags.Count(d => d.Severity == Severity.Error);
            items.Add(new("ledger", "台帳", snap.Loadable && errors == 0,
                snap.NewerSchema ? "schema がツールより新しい（読み取り専用）"
                : snap.Config is null ? "ledger.yml を読めない"
                : $"system {snap.Config.System}・schema {snap.Config.Schema}・機能 {snap.Features.Count}・検査事項 {snap.TestItems.Count}・変更要求 {snap.ChangeRequests.Count}・協議事項 {snap.Discussions.Count}・検査のエラー {errors}"));

            // 規模（YAML のファイル数）。快適な目安は 2 万まで、動作は 5 万まで確認した（docs/review/index-sizing-2026-11-07.md）
            var yamlFiles = snap.PresentIds.Count;
            items.Add(new("size", "台帳の規模", yamlFiles <= 50_000, $"YAML {yamlFiles:N0} ファイル（快適な目安は 20,000 まで、動作の確認は 50,000 まで）{(yamlFiles > 20_000 ? "・多い。check が数秒かかる" : "")}"));

            if (snap.Config is { } cfg)
            {
                var parts = new List<string>(); bool allOk = true;
                foreach (var r in cfg.Roots)
                {
                    var path = snap.Local is { } l && l.Roots.TryGetValue(r.Name, out var lp) ? lp : r.Path;
                    var ok = path is not null && Directory.Exists(path);
                    allOk &= ok;
                    parts.Add($"{r.Name}={(path is null ? "パス未設定" : ok ? "到達できる" : "見つからない")}");
                }
                items.Add(new("roots", "root の到達性", allOk, string.Join("・", parts)));
            }

            var (busy, holder) = new LedgerFileStore(dir).ProbeLock();
            items.Add(new("lock", "ロック", !busy, busy ? $"使用中: {holder}" : "空いている"));
            var journals = Directory.Exists(Path.Combine(dir, "journal")) ? Directory.GetDirectories(Path.Combine(dir, "journal")).Length : 0;
            items.Add(new("journal", "書き込みの残り", journals == 0, journals == 0 ? "なし" : $"{journals} 件（`trace check` で復旧）"));
            var backups = Directory.Exists(Path.Combine(dir, "backup")) ? Directory.GetDirectories(Path.Combine(dir, "backup")).Length : 0;
            items.Add(new("backup", "控え", true, $"{backups} 件（最新 10 件を残す）"));

            var index = new LedgerIndex(dir);
            var peek = index.Peek();
            if (!peek.Exists) items.Add(new("index", "SQLite の索引", null, "まだない（`trace scan` で作る。作り直せる控え）"));
            else if (peek.Broken) items.Add(new("index", "SQLite の索引", false, "壊れている（`trace scan --rebuild` で作り直す）"));
            else
            {
                var st = index.Stats();
                var stale = peek.Changed + peek.Added + peek.Removed;
                items.Add(new("index", "SQLite の索引", st.DbBytes < LedgerIndex.WarnBytes,
                    $"{Size(st.DbBytes)}・YAML {st.Files} ファイル・記録 {st.Entities} 件・{(stale == 0 ? "最新" : $"古い（変更 {peek.Changed}・追加 {peek.Added}・削除 {peek.Removed}。次の `trace scan` で追いつく）")}"
                    + (st.DbBytes >= LedgerIndex.WarnBytes ? "・大きすぎる（`trace scan --rebuild` で小さくなる）" : "")));
            }
        }

        if (c.Log.Dir is { } logDir && Directory.Exists(logDir))
        {
            var files = new DirectoryInfo(logDir).GetFiles("trace-*.jsonl");
            var total = files.Sum(f => f.Length);
            items.Add(new("log", "ログ", total < TraceLog.MaxTotalBytes, $"{files.Length} 日分・{FormatBytes(total)}（14 日・50 MB まで）"));
        }
        else items.Add(new("log", "ログ", true, c.Log.Enabled ? "まだない" : "無効"));
        items.Add(new("webview2", "WebView2 Runtime", null, "CLI では確認しない（窓の自己検査で確認）"));
        items.Add(new("external", "外部への送信", true, "すべて OFF（AI・PR・登録）"));

        c.Out.WriteLine(Render(items, c.Log.Dir, dir, includePaths: true));
        c.Log.Write(new DiagEvent(items.Where(i => i.Ok is not null).ToDictionary(i => i.Key, i => i.Ok!.Value)));

        if (bundle is not null)
        {
            try
            {
                var path = Path.GetFullPath(bundle, c.Cwd);
                if (File.Exists(path)) File.Delete(path);
                using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                {
                    Add(zip, "diag.txt", Render(items, null, null, includePaths: false));
                    Add(zip, "log-recent.jsonl", string.Join("\n", c.Log.Recent(2000)) + "\n");
                }
                c.Out.WriteLine($"問い合わせ用の zip を作りました: {path}（診断と直近のログ。内容は含まない。送るかどうかは利用者が決めます）");
            }
            catch (IOException e)
            {
                c.Err.WriteLine($"zip を作れませんでした: {e.Message}");
                return TraceApp.Usage;
            }
        }
        return items.Any(i => i.Ok == false) ? TraceApp.CheckFailed : TraceApp.Ok;
    }

    static void Add(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name);
        using var s = new StreamWriter(e.Open(), new UTF8Encoding(false));
        s.Write(text);
    }

    static string Render(List<Item> items, string? logDir, string? ledgerDir, bool includePaths)
    {
        var sb = new StringBuilder();
        sb.AppendLine("診断");
        foreach (var i in items)
            sb.AppendLine($"  {(i.Ok switch { true => "OK", false => "NG", null => "--" })}  {i.Label}: {(includePaths ? i.Detail : StripPaths(i.Detail))}");
        if (includePaths)
        {
            if (ledgerDir is not null) sb.AppendLine($"  台帳の場所: {ledgerDir}");
            if (logDir is not null) sb.AppendLine($"  ログの場所: {logDir}");
        }
        return sb.ToString().TrimEnd('\n');
    }

    // 問い合わせ用には、利用者名などを含みうるフォルダのパスを出さない
    static string StripPaths(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"[A-Za-z]:\\[^\s・（）]+|/(?:home|Users|tmp|var)/[^\s・（）]+", "<パス>");
}
