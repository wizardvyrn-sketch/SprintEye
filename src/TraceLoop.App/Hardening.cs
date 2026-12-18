using Microsoft.Web.WebView2.Core;

namespace TraceLoop.App;

/// <summary>
/// WebView2 の外向きの通信を止める（R-07、spec 02 §2.3.1）。何も設定しないと WebView2 は Microsoft へ自分で通信する（更新・設定・SmartScreen の URL 送信）。
/// 層: 起動引数（背景の通信・更新・計測・QUIC を止め、ループバック以外へ出ないプロキシを指す）・設定（開発者ツール等を無効）・
/// 要求の振り分け（自分のホスト以外への要求・遷移・新しい窓・ダウンロード・権限を拒否）。製品では常に全部有効。
/// </summary>
internal sealed class Hardening
{
    public const string FlagsArguments =
        "--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync --no-pings --disable-quic "
        + "--disable-features=msSmartScreenProtection,OptimizationHints";
    public const string ProxyArguments = "--proxy-server=http://127.0.0.1:9";
    public const string BrowserArguments = FlagsArguments + " " + ProxyArguments;

    public List<string> Blocked { get; } = [];

    public Hardening(CoreWebView2 core, CoreWebView2Environment env, string host, bool devTools)
    {
        var s = core.Settings;
        s.AreDevToolsEnabled = devTools; s.AreDefaultContextMenusEnabled = devTools; s.AreBrowserAcceleratorKeysEnabled = devTools;
        s.IsPasswordAutosaveEnabled = false; s.IsGeneralAutofillEnabled = false; s.IsBuiltInErrorPageEnabled = false;
        s.IsStatusBarEnabled = false; s.IsReputationCheckingRequired = false;

        static bool Own(string uri, string host)
        {
            try { var u = new Uri(uri); return u.Host == host || u.Host is "localhost" or "127.0.0.1" && Environment.GetEnvironmentVariable("TRACELOOP_DEV") == "1" || u.Scheme is "data" or "blob" or "about"; }
            catch (UriFormatException) { return false; }
        }
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (Own(e.Request.Uri, host)) return;
            lock (Blocked) Blocked.Add("resource");
            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked", "Content-Type: text/plain");
        };
        core.NavigationStarting += (_, e) => { if (!Own(e.Uri, host)) { e.Cancel = true; lock (Blocked) Blocked.Add("navigation"); } };
        core.FrameNavigationStarting += (_, e) => { if (!Own(e.Uri, host)) { e.Cancel = true; lock (Blocked) Blocked.Add("frame"); } };
        core.NewWindowRequested += (_, e) => { e.Handled = true; lock (Blocked) Blocked.Add("newwindow"); };
        core.DownloadStarting += (_, e) => { e.Cancel = true; lock (Blocked) Blocked.Add("download"); };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; };
    }
}
