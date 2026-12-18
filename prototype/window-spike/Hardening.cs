using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace WindowSpike;

// R-07: 外向きの通信の確認(使い捨て)。層ごとに入り切りできるようにして、どの層が何を止めるかを測る
internal static class Probe
{
    private const string Host = "trace.example";

    public static Task<int> RunAsync(NetOptions o, int timeoutMs, TextWriter output, TextWriter error)
    {
        var exit = 2;
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var wv = new WebView2();
        var win = new Window
        {
            Title = "window-spike probe", Width = 960, Height = 640, Content = wv, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000,
        };
        app.Startup += async (_, _) =>
        {
            win.Show();
            try { exit = await WorkAsync(wv, o, timeoutMs, output, error); }
            catch (Exception e) { error.WriteLine("probe failed: " + e); exit = 2; }
            finally { wv.Dispose(); win.Close(); app.Shutdown(); }
        };
        app.Run();
        return Task.FromResult(exit);
    }

    private static async Task<int> WorkAsync(WebView2 wv, NetOptions o, int timeoutMs, TextWriter output, TextWriter error)
    {
        var layers = o.Layers;
        var data = o.Data ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceLoopSpike", "webview2");
        var args = new List<string>();
        if (o.NetLog is not null) args.Add($"--log-net-log={o.NetLog} --net-log-capture-mode=Everything");
        if (layers.Contains("args")) args.Add(Hardening.BrowserArguments);
        if (o.DebugPort > 0)
        {
            // 開発版だけ。環境変数が無ければ開かない(製品版の経路では DebugPort を渡さない・渡しても拒否する)
            if (Environment.GetEnvironmentVariable("TRACELOOP_DEV") != "1") throw new InvalidOperationException("--debug-port は TRACELOOP_DEV=1 のときだけ使える");
            args.Add($"--remote-debugging-port={o.DebugPort} --remote-allow-origins=http://127.0.0.1:{o.DebugPort}");
        }
        if (layers.Contains("flags")) args.Add(Hardening.FlagsArguments);
        if (layers.Contains("proxy")) args.Add(Hardening.ProxyArguments);
        var opts = new CoreWebView2EnvironmentOptions { AdditionalBrowserArguments = string.Join(' ', args) };
        var env = await CoreWebView2Environment.CreateAsync(null, data, opts);
        await wv.EnsureCoreWebView2Async(env);
        var core = wv.CoreWebView2;
        var hard = new Hardening(core, env, Host, layers);
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "wwwroot-probe"), CoreWebView2HostResourceAccessKind.Deny);

        if (o.Url is not null)
        {
            // 開発用: 指定の URL を開いて保持する(Vite の開発サーバーなど)。試行はしない
            core.Navigate(o.Url);
            await Task.Delay(o.HoldMs > 0 ? o.HoldMs : timeoutMs);
            return 0;
        }
        core.Navigate($"https://{Host}/{o.Page}?sink={Uri.EscapeDataString(o.Sink)}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        string? json = null;
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            await Task.Delay(250);
            var r = await core.ExecuteScriptAsync("window.__probeDone ? JSON.stringify(window.__probe) : null");
            if (r != "null") { json = JsonSerializer.Deserialize<string>(r); break; }
        }
        if (json is null) { error.WriteLine($"probe timeout {timeoutMs}ms"); return 2; }
        // 最後に、新しい窓(window.open)とトップレベルの遷移を試す(NewWindowRequested・NavigationStarting の確認)
        await core.ExecuteScriptAsync($"window.open({JsonSerializer.Serialize(o.Sink + "/open")}); location.href = {JsonSerializer.Serialize(o.Sink + "/nav")};");
        await Task.Delay(1500);
        var result = new JsonObject
        {
            ["page"] = o.Page,
            ["layers"] = string.Join(',', layers.OrderBy(x => x)),
            ["results"] = JsonNode.Parse(json),
            ["blockedByHandlers"] = new JsonArray(hard.Blocked.Select(b => (JsonNode)JsonValue.Create(b)!).ToArray()),
            ["finalUri"] = core.Source,
        };
        output.WriteLine(result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        if (o.HoldMs > 0) await Task.Delay(o.HoldMs);
        return 0;
    }
}

internal sealed class Hardening
{
    // 層 args: Chromium の起動引数。背景の通信・更新・計測・QUIC を止め、ループバック以外はつながらないプロキシを指す。
    // --disable-features の名前は版により無視される。効果は測って確かめる
    public const string FlagsArguments =
        "--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync --no-pings --disable-quic "
        + "--disable-features=msSmartScreenProtection,OptimizationHints";
    public const string ProxyArguments = "--proxy-server=http://127.0.0.1:9";
    public const string BrowserArguments = FlagsArguments + " " + ProxyArguments;   // 層 args = flags + proxy(切り分け用に別々にも指定できる)

    public List<string> Blocked { get; } = new();

    public Hardening(CoreWebView2 core, CoreWebView2Environment env, string host, HashSet<string> layers)
    {
        if (layers.Contains("settings"))
        {
            var s = core.Settings;
            s.AreDevToolsEnabled = false; s.AreDefaultContextMenusEnabled = false; s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsPasswordAutosaveEnabled = false; s.IsGeneralAutofillEnabled = false; s.IsBuiltInErrorPageEnabled = false;
            s.IsStatusBarEnabled = false; s.IsReputationCheckingRequired = false;
        }
        if (layers.Contains("filter"))
        {
            static bool Own(string uri, string host)
            {
                try { var u = new Uri(uri); return u.Host == host || u.Scheme is "data" or "blob" or "about"; } catch { return false; }
            }
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (Own(e.Request.Uri, host)) return;
                lock (Blocked) Blocked.Add("resource:" + new Uri(e.Request.Uri).GetLeftPart(UriPartial.Path));
                e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
            };
            core.NavigationStarting += (_, e) => { if (!Own(e.Uri, host)) { e.Cancel = true; lock (Blocked) Blocked.Add("navigation:" + e.Uri); } };
            core.FrameNavigationStarting += (_, e) => { if (!Own(e.Uri, host)) { e.Cancel = true; lock (Blocked) Blocked.Add("frame:" + e.Uri); } };
            core.NewWindowRequested += (_, e) => { e.Handled = true; lock (Blocked) Blocked.Add("newwindow:" + e.Uri); };
            core.DownloadStarting += (_, e) => { e.Cancel = true; lock (Blocked) Blocked.Add("download:" + e.DownloadOperation.Uri); };
            core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; };
        }
    }
}
