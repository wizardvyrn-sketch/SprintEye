namespace TraceLoop.Bridge;

/// <summary>
/// 0.83A [仮案-70]: <c>TraceLoop.exe demo --ledger-dir &lt;フォルダ&gt;</c> の置き場所の規則（窓に依存しないので Linux でテストする）。
/// 画面の外の確認（StateScope 1.61A のステップの確認 <c>check</c>）が、見本の台帳を <c>trace check</c> などで読めるように場所を決める。
/// 他人のフォルダを消さないため、消して作り直すのは「前に demo が作った印（<see cref="Marker"/>）のあるフォルダ」だけ。
/// </summary>
public static class DemoFolder
{
    /// <summary>demo が作った台帳のフォルダに置く印のファイル。</summary>
    public const string Marker = ".traceloop-demo";

    /// <summary>
    /// フォルダを見本の台帳の置き場所として空にする。無い → そのまま（作るのは呼び出し側）、空 → そのまま、印あり → 中身を消す、
    /// それ以外（ファイル・印の無い中身のあるフォルダ）→ 断る（理由を返す。何も消さない）。成功なら null。
    /// </summary>
    public static string? Prepare(string dir)
    {
        if (File.Exists(dir)) return $"--ledger-dir にファイルが指定されました（フォルダを指定してください）: {dir}";
        if (!Directory.Exists(dir)) return null;
        if (!Directory.EnumerateFileSystemEntries(dir).Any()) return null;
        if (!File.Exists(Path.Combine(dir, Marker)))
            return $"--ledger-dir のフォルダは空でなく、demo が作ったものでもありません（消しません。空のフォルダか、無いフォルダを指定してください）: {dir}";
        foreach (var f in Directory.GetFiles(dir)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
        foreach (var d in Directory.GetDirectories(dir)) DeleteTree(d);
        return null;
    }

    /// <summary>作ったフォルダに印を置く。</summary>
    public static void Mark(string dir) => File.WriteAllText(Path.Combine(dir, Marker), "TraceLoop demo ledger (fictitious sample). Safe to delete.\n");

    static void DeleteTree(string dir)
    {
        foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }
}
