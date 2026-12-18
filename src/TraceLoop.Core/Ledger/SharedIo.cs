namespace TraceLoop.Core.Ledger;

/// <summary>
/// ファイルの読み書きの補助。読む側はロックしない設計（spec 03 §3.6.13）なので、読み取り中のファイルを書く側が置き換えられるよう、
/// 読むときは「書き込み・削除・置き換えを許す共有」で開く。書く側の置き換えは、読む側が一瞬つかんでいても短く再試行する。
/// </summary>
static class SharedIo
{
    public static byte[] ReadAllBytes(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[fs.Length];
        fs.ReadExactly(buf);
        return buf;
    }

    /// <summary>置き換え・削除を、他のプロセスが読んでいる間は少し待って再試行する（最大 約 2 秒）。</summary>
    public static void Retry(Action action)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < 100) { Thread.Sleep(20); }
        }
    }
}
