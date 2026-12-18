using System.IO;
using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace WindowSpike;

public static class Program
{
    // CLI は Run(args, out, err) の形(テストから呼べる)。窓は専用の STA スレッドで動かす。
    public static async Task<int> Main(string[] args)
    {
        // Windows のコンソールは既定で CP932。リダイレクトしても文字化けしないよう UTF-8(BOM なし)にそろえる
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        return await Run(args, Console.Out, Console.Error);
    }

    public static async Task<int> Run(string[] args, TextWriter output, TextWriter error)
    {
        var root = new RootCommand("window-spike: WPF + WebView2 の橋渡しと System.CommandLine の確認(使い捨て)");

        var echoText = new Argument<string>("text") { Description = "そのまま返す文字列" };
        var echo = new Command("echo", "CLI だけで動く確認(窓なし)");
        echo.Arguments.Add(echoText);
        echo.SetAction((ParseResult pr, CancellationToken _) => { output.WriteLine(pr.GetValue(echoText)); return Task.FromResult(0); });
        root.Subcommands.Add(echo);

        var timeout = new Option<int>("--timeout-ms") { Description = "自己検査の上限時間", DefaultValueFactory = _ => 30000 };
        var visible = new Option<bool>("--visible") { Description = "自己検査でも窓を見える位置に出す(既定は画面の外)" };
        var www = new Option<string>("--www") { Description = "配信するフォルダ名(実行ファイルの隣)。React の成果物は wwwroot-react", DefaultValueFactory = _ => "wwwroot" };
        var selftest = new Command("selftest", "窓を開いて橋渡しを自己検査し、結果の JSON を出して終了する(0=成功 1=失敗 2=時間切れ/起動失敗)");
        selftest.Options.Add(timeout);
        selftest.Options.Add(visible);
        selftest.Options.Add(www);
        selftest.SetAction((ParseResult pr, CancellationToken _) =>
        {
            // CI（R-17）: 窓を作れない環境を、固まらずに区別して返す。3 = 対話できるデスクトップがない、4 = WebView2 Runtime がない
            var pf = Preflight(error);
            return pf != 0 ? Task.FromResult(pf) : RunOnSta(() => HostWindow.RunAsync(selfTest: true, pr.GetValue(timeout), pr.GetValue(visible), pr.GetValue(www)!, output, error));
        });
        root.Subcommands.Add(selftest);

        // R-07: 外向きの通信の確認。窓を開いて probe ページが「外へ出ようとする」試行を行い、結果の JSON を出す
        var data = new Option<string?>("--data") { Description = "WebView2 の利用者データのフォルダ(空のフォルダを渡すと初回起動の通信も見える)" };
        var harden = new Option<string?>("--harden") { Description = "有効にする層(カンマ区切り): args,settings,filter。all で全部" };
        var netlog = new Option<string?>("--netlog") { Description = "Chromium の NetLog の出力先(--log-net-log)" };
        var sink = new Option<string>("--sink") { Description = "試行の送り先(例 http://127.0.0.1:18765)", DefaultValueFactory = _ => "http://127.0.0.1:18765" };
        var page = new Option<string>("--page") { Description = "probe ページ名(probe.html / probe-csp.html)", DefaultValueFactory = _ => "probe.html" };
        var hold = new Option<int>("--hold-ms") { Description = "試行のあと、背景の通信を見るために開いたままにする時間", DefaultValueFactory = _ => 0 };
        var url = new Option<string?>("--url") { Description = "開発用: この URL を開いて --hold-ms だけ保持する(試行はしない。例 Vite の開発サーバー)" };
        var dbgPort = new Option<int>("--debug-port") { Description = "開発用: CDP のデバッグポート(環境変数 TRACELOOP_DEV=1 のときだけ開く。製品版は開かない)", DefaultValueFactory = _ => 0 };
        var probe = new Command("probe", "外向きの通信の試行(R-07)。0=成功");
        foreach (Option o in new Option[] { data, harden, netlog, sink, page, hold, timeout, url, dbgPort }) probe.Options.Add(o);
        probe.SetAction((ParseResult pr, CancellationToken _) => RunOnSta(() => Probe.RunAsync(
            new NetOptions(pr.GetValue(data), pr.GetValue(harden), pr.GetValue(netlog), pr.GetValue(sink)!, pr.GetValue(page)!, pr.GetValue(hold), pr.GetValue(url), pr.GetValue(dbgPort)), pr.GetValue(timeout), output, error)));
        root.Subcommands.Add(probe);

        // R-09: 契約 v1 の headless テスト(窓なし)と、C# の登録から TypeScript の型を生成
        var bt = new Command("bridge-test", "契約 v1 の headless テスト(0=全部合格)");
        bt.SetAction((ParseResult pr, CancellationToken _) => BridgeTest.RunAsync(output));
        root.Subcommands.Add(bt);
        var trOut = new Option<string>("--out") { Description = "出力先(.json)", Required = true };
        var tr = new Command("bridge-transcript", "適合の記録(C# の本物の出力)を書き出す。ui/test/client.test.ts が使う");
        tr.Options.Add(trOut);
        tr.SetAction((ParseResult pr, CancellationToken _) => BridgeTest.TranscriptAsync(pr.GetValue(trOut)!));
        root.Subcommands.Add(tr);
        var genOut = new Option<string>("--out") { Description = "出力先(.ts)", Required = true };
        var gen = new Command("gen-ts", "契約の型を C# の登録から TypeScript に生成する");
        gen.Options.Add(genOut);
        gen.SetAction((ParseResult pr, CancellationToken _) => { File.WriteAllText(pr.GetValue(genOut)!, TsGen.Generate(), new System.Text.UTF8Encoding(false)); output.WriteLine("wrote " + pr.GetValue(genOut)); return Task.FromResult(0); });
        root.Subcommands.Add(gen);

        var open = new Command("open", "窓を開く(手で確かめる用)");
        open.Options.Add(www);
        open.SetAction((ParseResult pr, CancellationToken _) => RunOnSta(() => HostWindow.RunAsync(selfTest: false, 0, true, pr.GetValue(www)!, output, error)));
        root.Subcommands.Add(open);

        return await root.Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error });
    }

    /// <summary>窓の自己検査の前提を確かめる。0 = 進める、3 = 対話できるデスクトップがない（サービス・非対話のセッション）、4 = WebView2 Runtime がない。環境変数で再現できる（SPIKE_FORCE_NONINTERACTIVE=1、SPIKE_FORCE_NO_WEBVIEW2=1）。</summary>
    public static int Preflight(TextWriter error)
    {
        if (Environment.GetEnvironmentVariable("SPIKE_FORCE_NONINTERACTIVE") == "1" || !Environment.UserInteractive)
        { error.WriteLine("preflight: no interactive desktop session (exit 3). The window self-test needs one; run it on a runner/host with a desktop."); return 3; }
        try
        {
            if (Environment.GetEnvironmentVariable("SPIKE_FORCE_NO_WEBVIEW2") == "1") throw new Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException(new InvalidOperationException("forced"));
            var v = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
            error.WriteLine("preflight: WebView2 Runtime " + v);
        }
        catch (Exception e) when (e is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException)
        { error.WriteLine("preflight: WebView2 Runtime not found (exit 4). Install the Evergreen runtime."); return 4; }
        return 0;
    }

    private static Task<int> RunOnSta(Func<Task<int>> body)
    {
        var tcs = new TaskCompletionSource<int>();
        var th = new Thread(() =>
        {
            try { tcs.SetResult(body().GetAwaiter().GetResult()); }
            catch (Exception e) { tcs.SetException(e); }
        });
        th.SetApartmentState(ApartmentState.STA);
        th.Start();
        return tcs.Task;
    }
}

internal sealed record NetOptions(string? Data, string? Harden, string? NetLog, string Sink, string Page, int HoldMs, string? Url = null, int DebugPort = 0)
{
    public HashSet<string> Layers => (Harden ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .SelectMany(x => x == "all" ? new[] { "args", "settings", "filter" } : new[] { x }).ToHashSet();
}

internal static class HostWindow
{
    private const string Host = "trace.example"; // .local は mDNS の解決待ちで約 2 秒遅れる

    // WebView2 の初期化はアプリのイベントループが動いてから(Application.Run の中)でないとできない
    public static Task<int> RunAsync(bool selfTest, int timeoutMs, bool visible, string wwwFolder, TextWriter output, TextWriter error)
    {
        var exit = 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var wv = new WebView2();
        var win = new Window
        {
            Title = "window-spike", Width = 960, Height = 640, Content = wv,
            ShowInTaskbar = visible, WindowStartupLocation = visible ? WindowStartupLocation.CenterScreen : WindowStartupLocation.Manual,
            Left = visible ? 0 : -32000, Top = visible ? 0 : -32000,
        };
        app.Startup += async (_, _) =>
        {
            win.Show();
            try { exit = await WorkAsync(win, wv, selfTest, timeoutMs, wwwFolder, output, error); }
            catch (Exception e) { error.WriteLine("init failed: " + e.Message); exit = 2; }
            finally { wv.Dispose(); win.Close(); app.Shutdown(); }
        };
        app.Run();
        return Task.FromResult(exit);
    }

    private static async Task<int> WorkAsync(Window win, WebView2 wv, bool selfTest, int timeoutMs, string wwwFolder, TextWriter output, TextWriter error)
    {
        var sinceProcessStart = () => (long)(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        // 利用者データは自分の置き場所(ユーザーのブラウザとは別)
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceLoopSpike", "webview2");
        var coldProfile = !Directory.Exists(data);
        var tInitStart = sinceProcessStart();
        var env = await CoreWebView2Environment.CreateAsync(null, data);
        await wv.EnsureCoreWebView2Async(env);
        var tInitDone = sinceProcessStart();

        var www = Path.Combine(AppContext.BaseDirectory, wwwFolder);
        // ポートを開かずに画面を配信する。Deny は「他のオリジンからこのフォルダの資源を読む許可」の扱いで、ページの外向き通信を止めるものではない(R-07 で実測。外向きの遮断は Hardening.cs)
        wv.CoreWebView2.SetVirtualHostNameToFolderMapping(Host, www, CoreWebView2HostResourceAccessKind.Deny);

        var bridge = new Bridge(json => { wv.CoreWebView2.PostWebMessageAsJson(json); return Task.CompletedTask; }, requireHello: false);
        LegacyHandlers.Register(bridge);   // 窓の自己検査用(ping・fail・big・slow・selftest.report)
        wv.CoreWebView2.WebMessageReceived += (_, e) => _ = bridge.HandleAsync(e.WebMessageAsJson);

        var firstRequest = new TaskCompletionSource<long>();
        wv.CoreWebView2.WebMessageReceived += (_, _) => firstRequest.TrySetResult(sinceProcessStart());

        wv.CoreWebView2.Navigate($"https://{Host}/index.html" + (selfTest ? "?selftest=1" : ""));

        if (!selfTest)
        {
            var closed = new TaskCompletionSource();
            win.Closed += (_, _) => closed.TrySetResult();
            await closed.Task;
            return 0;
        }

        var done = await Task.WhenAny(bridge.SelfTestReport.Task, Task.Delay(timeoutMs));
        if (done != bridge.SelfTestReport.Task) { error.WriteLine($"timeout {timeoutMs}ms"); return 2; }
        var report = bridge.SelfTestReport.Task.Result;
        if (report is JsonObject ro)
            ro["host"] = new JsonObject
            {
                ["coldProfile"] = coldProfile, ["initStartMs"] = tInitStart, ["webview2ReadyMs"] = tInitDone,
                ["firstMessageMs"] = firstRequest.Task.IsCompleted ? firstRequest.Task.Result : -1, ["reportMs"] = sinceProcessStart(),
            };
        output.WriteLine(report?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return report?["passed"]?.GetValue<bool>() == true ? 0 : 1;
    }
}
