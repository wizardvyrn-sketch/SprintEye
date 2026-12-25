using System.Net.WebSockets;
using System.Text;
using Microsoft.Extensions.FileProviders;
using TraceLoop.App;
using TraceLoop.Bridge;
using TraceLoop.Core.Ledger;

// 開発用のサーバー（配布しない）。画面（ui/dist）を配り、WebView2 の postMessage の代わりに WebSocket で本物の処理につなぐ。
// つなぐたびに見本の台帳（架空）を新しく作る（TraceLoop.exe demo と同じ）。このPCの中からだけ使える。
//   dotnet run --project tools/TraceLoop.WebHost -- [--port 5098] [--ledger-dir <見本を作るフォルダ>]
string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
var port = int.Parse(Opt("--port") ?? "5098");
var ledgerDir = Opt("--ledger-dir");
var repo = DemoLedger.FindRepoRoot(null) ?? throw new InvalidOperationException("リポジトリの中で実行してください（samples/ が要ります）");
var dist = Path.Combine(repo, "src", "TraceLoop.App", "ui", "dist");
if (!File.Exists(Path.Combine(dist, "index.html"))) throw new InvalidOperationException("画面が未作成です。src/TraceLoop.App/ui で npm run build を実行してください");
var version = typeof(LedgerStore).Assembly.GetName().Version?.ToString() ?? "0.0";

var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => k.ListenLocalhost(port));
var app = builder.Build();
var origins = new[] { $"http://localhost:{port}", $"http://127.0.0.1:{port}" };
app.UseWebSockets();
app.MapGet("/", () => Page());
app.MapGet("/index.html", () => Page());
// 本物の窓と同じ口（window.chrome.webview）を、WebSocket で用意する。画面のコードは変えない
app.MapGet("/webhost-shim.js", () => Results.Text("""
    (() => {
      const ws = new WebSocket(location.origin.replace(/^http/, 'ws') + '/bridge');
      const queue = [], handlers = [];
      ws.onopen = () => { for (const m of queue.splice(0)) ws.send(m); };
      ws.onmessage = (e) => { const data = JSON.parse(e.data); for (const h of handlers) h({ data }); };
      const webview = {
        postMessage: (m) => { const s = JSON.stringify(m); if (ws.readyState === 1) ws.send(s); else queue.push(s); },
        addEventListener: (t, h) => { if (t === 'message') handlers.push(h); },
      };
      window.chrome = Object.assign(window.chrome || {}, { webview });
    })();
    """, "text/javascript"));
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(dist) });
app.Map("/bridge", async (HttpContext c) =>
{
    // 別のサイトのページからつながせない（ブラウザーが付ける Origin を見る）
    if (!c.WebSockets.IsWebSocketRequest || !origins.Contains(c.Request.Headers.Origin.ToString())) { c.Response.StatusCode = 403; return; }
    using var ws = await c.WebSockets.AcceptWebSocketAsync();
    var dir = DemoLedger.Create(repo, ledgerDir);
    using var sendLock = new SemaphoreSlim(1, 1);
    var bridge = new Bridge(async json =>
    {
        await sendLock.WaitAsync();
        try { if (ws.State == WebSocketState.Open) await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None); }
        catch (WebSocketException) { }
        finally { sendLock.Release(); }
    }, null, version, LedgerStore.SupportedSchema.ToString());
    AppHandlers.Register(bridge, dir);
    var local = Directory.CreateTempSubdirectory("traceloop-webhost-").FullName;
    WorkflowHandlers.Register(bridge, new WorkflowEnv { LedgerDir = dir, Host = new NoDialogs(), LocalAppData = local, OnLedger = d => AppHandlers.Register(bridge, d) });
    var running = new List<Task>();
    try
    {
        var buf = new byte[64 * 1024];
        while (ws.State == WebSocketState.Open)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do { r = await ws.ReceiveAsync(buf, c.RequestAborted); ms.Write(buf, 0, r.Count); } while (!r.EndOfMessage);
            if (r.MessageType == WebSocketMessageType.Close) break;
            running.RemoveAll(t => t.IsCompleted);
            running.Add(bridge.HandleAsync(Encoding.UTF8.GetString(ms.ToArray())));
        }
    }
    catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
    finally
    {
        bridge.Shutdown();
        await Task.WhenAll(running);
        foreach (var d in ledgerDir is null ? new[] { local, dir } : [local]) try { Directory.Delete(d, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
});
// 画面の最初の呼びかけ（hello）の期限は 5 秒。初回の見本づくり（解析の読み込みで数秒かかる）で過ぎないよう、受け付ける前に一度作って捨てておく
Directory.Delete(DemoLedger.Create(repo), true);
Console.WriteLine($"http://localhost:{port}/index.html?lang=ja");
app.Run();

IResult Page() => Results.Text(File.ReadAllText(Path.Combine(dist, "index.html")).Replace("<head>", "<head><script src=\"/webhost-shim.js\"></script>"), "text/html; charset=utf-8");

/// <summary>ファイルを選ぶ・保存する窓は無い（どれも「やめた」になる）。</summary>
sealed class NoDialogs : IHostServices
{
    public Task<string?> PickFolderAsync(string purpose, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>([]);
    public Task<bool> CopyTextAsync(string text, CancellationToken ct) => Task.FromResult(false);
    public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct) => Task.FromResult<string?>(null);
}
