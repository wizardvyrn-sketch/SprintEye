using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using TraceLoop.Bridge;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.App;

/// <summary>
/// TraceLoop の窓（WPF + WebView2。画面は React）。<c>open</c> で台帳を開き、<c>demo</c> で見本の台帳を開き、<c>selftest</c> で窓を画面の外に開いて
/// 画面の主な操作（概要・機能候補の確定・未決一覧と採用の決定）を本物の経路で自己検査する。終了コード: 0=成功 1=失敗 2=時間切れ・起動失敗
/// 3=対話できるデスクトップがない 4=WebView2 Runtime がない 5=台帳を開けない。
/// </summary>
public static class Program
{
    const string Host = "trace.example";   // .local は mDNS の解決待ちで約 2 秒遅れる

    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        return await Run(args, Console.Out, Console.Error);
    }

    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error)
    {
        var root = new RootCommand("TraceLoop（仮称）: 要件・仕様・コード・テスト・協議を ID でつなぐ台帳の画面");
        var ledger = new Option<string?>("--ledger") { Description = "台帳のフォルダ（省略時は環境変数 TRACELOOP_LEDGER、現在のフォルダ、既定の置き場所の順に探す）" };
        var repo = new Option<string?>("--repo") { Description = "見本の台帳（samples/）を探すリポジトリのフォルダ（省略時は実行ファイルの上を探す）" };
        var timeout = new Option<int>("--timeout-ms") { Description = "自己検査の上限時間", DefaultValueFactory = _ => 60000 };
        var visible = new Option<bool>("--visible") { Description = "自己検査でも窓を見える位置に出す（既定は画面の外）" };
        var url = new Option<string?>("--url") { Description = "開発用: 画面を Vite の開発サーバーから読む（環境変数 TRACELOOP_DEV=1 のときだけ）" };

        // 画面を出す（引数なしの起動も同じ）。台帳が見つからなければ、台帳なしで「はじめる」（プロジェクトを作る・台帳を開く）から始める。
        // ただし --ledger・環境変数で指定した台帳が開けないときは、黙って始めずにエラーにする
        async Task<int> OpenWindow(ParseResult pr)
        {
            var flag = pr.GetValue(ledger);
            var envLedger = Environment.GetEnvironmentVariable(LedgerLocator.EnvName);
            var (dir, problem) = LedgerLocator.Resolve(flag, envLedger, Directory.GetCurrentDirectory());
            var explicitly = !string.IsNullOrWhiteSpace(flag) || !string.IsNullOrWhiteSpace(envLedger);
            if (dir is null && explicitly) { error.WriteLine(problem); return 5; }
            var quiet = new StringWriter();
            var pf = Preflight(quiet);
            if (pf != 0) { error.WriteLine(quiet.ToString().Trim()); return pf; }
            return await OnSta(() => HostWindow.RunAsync(dir, selfTest: false, 0, true, pr.GetValue(url), output, error));
        }
        var open = new Command("open", "台帳を開いて画面を出す（台帳が無ければ、プロジェクトを作るところから始める）");
        open.Options.Add(ledger); open.Options.Add(url);
        open.SetAction((ParseResult pr, CancellationToken _) => OpenWindow(pr));
        root.Subcommands.Add(open);
        root.Options.Add(ledger); root.Options.Add(url);
        root.SetAction((ParseResult pr, CancellationToken _) => OpenWindow(pr));

        var demo = new Command("demo", "見本の台帳（架空）を作って画面を出す");
        // 0.83A [仮案-70]: 台帳を置くフォルダ（画面の外の確認 = StateScope の check が trace check で読むため）。無い・空・前の demo のものだけ使う
        var demoDir = new Option<string?>("--ledger-dir") { Description = "見本の台帳を作るフォルダ（無いか空のフォルダ、または前に demo が作ったフォルダ。省略時は一時の場所）" };
        demo.Options.Add(repo); demo.Options.Add(url); demo.Options.Add(demoDir);
        demo.SetAction(async (ParseResult pr, CancellationToken _) =>
        {
            var rr = DemoLedger.FindRepoRoot(pr.GetValue(repo));
            if (rr is null) { error.WriteLine("samples/ledger-focuscoach が見つかりません。--repo でリポジトリのフォルダを指定してください"); return 5; }
            string dir;
            try { dir = DemoLedger.Create(rr, pr.GetValue(demoDir)); }
            catch (IOException e) { error.WriteLine(e.Message); return 5; }
            output.WriteLine("見本の台帳: " + dir);
            return await OnSta(() => HostWindow.RunAsync(dir, selfTest: false, 0, true, pr.GetValue(url), output, error, rr, freshProfile: true));
        });
        root.Subcommands.Add(demo);

        var self = new Command("selftest", "見本の台帳で窓を開き、画面の主な操作を自己検査して結果の JSON を出す");
        self.Options.Add(repo); self.Options.Add(timeout); self.Options.Add(visible);
        self.SetAction(async (ParseResult pr, CancellationToken _) =>
        {
            var pf = Preflight(error);
            if (pf != 0) return pf;
            var rr = DemoLedger.FindRepoRoot(pr.GetValue(repo));
            if (rr is null) { error.WriteLine("samples/ledger-focuscoach が見つかりません。--repo でリポジトリのフォルダを指定してください"); return 5; }
            var dir = DemoLedger.Create(rr);
            try { return await OnSta(() => HostWindow.RunAsync(dir, selfTest: true, pr.GetValue(timeout), pr.GetValue(visible), null, output, error, rr)); }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        });
        root.Subcommands.Add(self);

        // 手順書の画像を作る: 窓を画面の外で動かし、画面を手順どおりに操作しながら、WebView2 の描画を PNG で保存する（デスクトップの操作・スクリーンショットは使わない）
        var shotsOut = new Option<string>("--out") { Description = "PNG を書き出すフォルダ", Required = true };
        var shots = new Command("shots", "手順書用の画面の画像を作る（窓を画面の外で動かし、「はじめる」から取り込み・確認までを操作して PNG に保存する）") { Hidden = true };
        shots.Options.Add(repo); shots.Options.Add(timeout); shots.Options.Add(shotsOut);
        shots.SetAction(async (ParseResult pr, CancellationToken _) =>
        {
            var pf = Preflight(error);
            if (pf != 0) return pf;
            var rr = DemoLedger.FindRepoRoot(pr.GetValue(repo));
            if (rr is null) { error.WriteLine("samples/ledger-focuscoach が見つかりません。--repo でリポジトリのフォルダを指定してください"); return 5; }
            var outDir = Path.GetFullPath(pr.GetValue(shotsOut)!);
            return await OnSta(() => HostWindow.RunAsync(null, selfTest: false, pr.GetValue(timeout), false, null, output, error, rr, outDir));
        });
        root.Subcommands.Add(shots);

        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
    }

    /// <summary>窓の前提を確かめる。0=進める 3=対話できるデスクトップがない 4=WebView2 Runtime がない（環境変数 TRACELOOP_FORCE_NONINTERACTIVE=1・TRACELOOP_FORCE_NO_WEBVIEW2=1 で再現できる）。</summary>
    public static int Preflight(TextWriter error)
    {
        if (Environment.GetEnvironmentVariable("TRACELOOP_FORCE_NONINTERACTIVE") == "1" || !Environment.UserInteractive)
        { error.WriteLine("preflight: no interactive desktop session (exit 3). The window self-test needs one."); return 3; }
        try
        {
            if (Environment.GetEnvironmentVariable("TRACELOOP_FORCE_NO_WEBVIEW2") == "1") throw new WebView2RuntimeNotFoundException(new InvalidOperationException("forced"));
            error.WriteLine("preflight: WebView2 Runtime " + CoreWebView2Environment.GetAvailableBrowserVersionString());
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException)
        { error.WriteLine("preflight: WebView2 Runtime not found (exit 4). Install the Evergreen runtime."); return 4; }
        return 0;
    }

    static Task<int> OnSta(Func<Task<int>> body)
    {
        var tcs = new TaskCompletionSource<int>();
        var th = new Thread(() => { try { tcs.SetResult(body().GetAwaiter().GetResult()); } catch (Exception e) { tcs.SetException(e); } });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        return tcs.Task;
    }

    internal static string AppVersion() => (typeof(Program).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "0").Split('+')[0];
}

internal static class HostWindow
{
    const string Host = "trace.example";

    // WebView2 の初期化はアプリのイベントループが動いてから（Application.Run の中）でないとできない
    /// <param name="ledgerDir">開く台帳。null なら台帳なしで始める（画面は「はじめる」）。</param>
    /// <param name="repoRoot">見本（samples/）のある場所。自己検査・見本の画面だけが使う。</param>
    /// <param name="freshProfile">利用者の WebView2 プロファイルを使わず、毎回まっさらの一時プロファイルで開く（`demo`。自己検査・画像の作成はいつも一時）。</param>
    public static Task<int> RunAsync(string? ledgerDir, bool selfTest, int timeoutMs, bool visible, string? devUrl, TextWriter output, TextWriter error, string? repoRoot = null, string? shotsDir = null, bool freshProfile = false)
    {
        var exit = 2;
        // 使い捨てのプロファイル（spec 05 §5.10 [仮案-57]）。消すのは窓と WebView2 を閉じてブラウザーのプロセスが終わってから
        var profile = selfTest || shotsDir is not null || freshProfile ? new TempProfile() : null;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var wv = new WebView2();
        var win = new Window
        {
            Title = "TraceLoop", Width = 1280, Height = shotsDir is null ? 820 : 940, Content = wv,
            ShowInTaskbar = visible, WindowStartupLocation = visible ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual,
            Left = visible ? 0 : -32000, Top = visible ? 0 : -32000,
        };
        app.Startup += async (_, _) =>
        {
            win.Show();
            try { exit = await WorkAsync(win, wv, ledgerDir, selfTest, timeoutMs, devUrl, output, error, repoRoot, shotsDir, profile); }
            catch (Exception e) { error.WriteLine("init failed: " + e.GetType().Name + ": " + e.Message); exit = 2; }
            finally
            {
                wv.Dispose(); win.Close();
                if (profile is not null) await profile.DeleteAsync(error);
                app.Shutdown();
            }
        };
        app.Run();
        return Task.FromResult(exit);
    }

    static async Task<int> WorkAsync(Window win, WebView2 wv, string? ledgerDir, bool selfTest, int timeoutMs, string? devUrl, TextWriter output, TextWriter error, string? repoRoot, string? shotsDir, TempProfile? profile)
    {
        var auto = selfTest || shotsDir is not null;   // 自己検査・画像の作成は、利用者のデータに触れず、ログも書かない
        var dev = Environment.GetEnvironmentVariable("TRACELOOP_DEV") == "1";
        if (devUrl is not null && !dev) throw new InvalidOperationException("--url は TRACELOOP_DEV=1 のときだけ使える");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // 利用者データは自分の置き場所（ユーザーのブラウザとは別）。自己検査・画像の作成・見本（demo）は毎回空の一時の場所
        //（初回起動の挙動も含めて確かめる。見本で選んだ言語などは利用者の設定に残さない）
        var data = profile?.Dir ?? Path.Combine(local, "TraceLoop", "webview2");
        var args = Hardening.BrowserArguments;
        if (dev && Environment.GetEnvironmentVariable("TRACELOOP_DEBUG_PORT") is { } dp && int.TryParse(dp, out var port) && port > 0)
            args += $" --remote-debugging-port={port} --remote-allow-origins=http://127.0.0.1:{port}";   // 開発版だけ（環境変数が無ければ開かない）
        var env = await CoreWebView2Environment.CreateAsync(null, data, new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = args });
        profile?.Watch(env);
        await wv.EnsureCoreWebView2Async(env);
        var core = wv.CoreWebView2;
        var hard = new Hardening(core, env, Host, devTools: dev);
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Deny);

        // ログ（台帳の外の logs/。内容は書かない）。自己検査では書かない
        var log = auto ? TraceLog.Off : new TraceLog(TraceLog.DefaultDir(), TimeProvider.System, LogSource.App);
        log.Cleanup();
        log.BeginRequest();
        log.Write(new StartEvent(Program.AppVersion(), Contract.Version, LedgerStore.SupportedSchema, CurrentOs(), new ExternalState(false, false, false)));

        var report = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bridge = new TraceLoop.Bridge.Bridge(json => { core.PostWebMessageAsJson(json); return Task.CompletedTask; }, log, Program.AppVersion(), LedgerStore.SupportedSchema.ToString());
        // 台帳に結び付いた要求（概要・機能・未決一覧・地図）は、台帳が決まってから（最初から、または「はじめる」で作る・開く）登録する。切り替えは同じ種類で上書きする
        if (ledgerDir is not null) AppHandlers.Register(bridge, ledgerDir, log: log);
        // 自己検査では、ダイアログの代わりに決まったサンプルを選び、台帳は一時の場所に作る（利用者のデータに触れない）
        // 画像の作成では、画面に出るパスに利用者名が入らないよう、短い決まった場所（C:\TraceLoopDemo）を使う
        var demoRoot = shotsDir is null ? null : ShotsHost.PickRoot();
        var wfTmp = shotsDir is not null ? Path.Combine(demoRoot!, "local") : selfTest ? Path.Combine(Path.GetTempPath(), "traceloop-wf-" + Guid.NewGuid().ToString("N")[..8]) : null;
        IHostServices host = shotsDir is not null ? new ShotsHost(repoRoot ?? throw new InvalidOperationException("画像の作成には repoRoot が要る"), demoRoot!)
            : selfTest ? new SelfTestHost(repoRoot ?? throw new InvalidOperationException("自己検査には repoRoot が要る"), wfTmp!) : new WpfHostServices(win);
        WorkflowHandlers.Register(bridge, new WorkflowEnv { LedgerDir = ledgerDir, Host = host, Log = log, LocalAppData = wfTmp is null ? null : shotsDir is not null ? wfTmp : Path.Combine(wfTmp, "local"), OnLedger = d => AppHandlers.Register(bridge, d, log: log) });
        if (shotsDir is not null)
        {
            core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Light;   // 手順書は明るい配色で
            // 画面から「いまの描画を PNG で保存して」と頼まれる（WebView2 の CapturePreview。窓が画面の外でも描画される）
            bridge.Register<JsonElement, object>("shots.capture", Kind.Command, async (_, p) =>
            {
                var name = p.GetProperty("name").GetString() ?? "";
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9-]{1,40}$")) throw new BridgeException(Codes.InvalidPayload, "画像の名前が正しくありません");
                Directory.CreateDirectory(shotsDir);
                using var ms = new MemoryStream();
                await win.Dispatcher.InvokeAsync(() => core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms)).Task.Unwrap();
                await File.WriteAllBytesAsync(Path.Combine(shotsDir, name + ".png"), ms.ToArray());
                return new { saved = name, bytes = ms.Length };
            });
        }
        if (auto) bridge.Register<JsonElement, object>("selftest.report", Kind.Query, (_, p) => { report.TrySetResult(JsonNode.Parse(p.GetRawText())); return Task.FromResult<object>(new { received = true }); });
        core.WebMessageReceived += (_, e) => _ = bridge.HandleAsync(e.WebMessageAsJson);

        core.Navigate(devUrl ?? $"https://{Host}/index.html" + (selfTest ? "?selftest=1&lang=ja" : shotsDir is not null ? "?shots=1&lang=ja" : ""));

        if (!auto)
        {
            var closed = new TaskCompletionSource();
            win.Closed += (_, _) => { bridge.Shutdown(); closed.TrySetResult(); };
            await closed.Task;
            log.Write(new ShutdownEvent(0, 0));
            return 0;
        }

        var done = await Task.WhenAny(report.Task, Task.Delay(timeoutMs));
        if (done != report.Task) { error.WriteLine($"timeout {timeoutMs}ms"); return 2; }
        var result = report.Task.Result;
        if (result is JsonObject ro) ro["blocked"] = hard.Blocked.Count;
        output.WriteLine(result?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (wfTmp is not null && shotsDir is null) try { Directory.Delete(wfTmp, true); } catch (IOException) { }
        if (demoRoot is not null) ShotsHost.Cleanup(demoRoot);
        return result?["passed"]?.GetValue<bool>() == true ? 0 : 1;
    }

    static LogOs CurrentOs() => OperatingSystem.IsWindows() ? LogOs.Windows : LogOs.Other;
}
