using Microsoft.Web.WebView2.Core;

namespace TraceLoop.App;

/// <summary>
/// 使い捨ての WebView2 プロファイル（spec 05 §5.10 [仮案-57]）。自己検査・画像の作成・見本（<c>demo</c>）が使う。
/// 利用者のプロファイル（%LOCALAPPDATA%\TraceLoop\webview2。言語の設定などが残る）に触れず、毎回まっさらで始める。
/// 消すのは、窓と WebView2 を閉じてブラウザーのプロセスが終わってから（動いている間はファイルが使用中で消せない。
/// 0.65C までは終わる前に消そうとして、失敗を黙って捨てていた）。消せなかったときはパスをエラー出力に出す。
/// </summary>
internal sealed class TempProfile
{
    static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(10);
    readonly TaskCompletionSource exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool watched;

    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "traceloop-wv2-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>この場所で作った環境のブラウザーのプロセスの終わりを待てるようにする（環境を作った直後に呼ぶ）。</summary>
    public void Watch(CoreWebView2Environment env)
    {
        watched = true;
        env.BrowserProcessExited += (_, _) => exited.TrySetResult();
    }

    /// <summary>ブラウザーのプロセスの終わりを待って（最長 10 秒）消す。使用中なら少し待って数回やり直す。</summary>
    public async Task DeleteAsync(TextWriter error)
    {
        if (watched) await Task.WhenAny(exited.Task, Task.Delay(ExitWait));
        for (var i = 0; ; i++)
        {
            if (!Directory.Exists(Dir)) return;
            try { Directory.Delete(Dir, true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (i >= 10) { error.WriteLine($"一時の WebView2 の設定フォルダを消せませんでした（手で消せます）: {Dir}"); return; }
                await Task.Delay(300);
            }
        }
    }
}
