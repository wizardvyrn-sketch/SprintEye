namespace TraceLoop.Core.Ledger;

/// <summary>
/// 台帳フォルダの場所を決める。順番: 明示の指定（--ledger）→ 環境変数 TRACELOOP_LEDGER → 現在のフォルダ（ledger.yml がある）→
/// 既定の置き場所（%LOCALAPPDATA%/TraceLoop/ledgers/）に台帳が 1 つだけあればそれ。既定の場所の名前は正式名称（U-01-2）で変わる（spec 03 §3.6.13）。
/// </summary>
public static class LedgerLocator
{
    public const string EnvName = "TRACELOOP_LEDGER";

    public static string DefaultBase(string? localAppData = null)
    {
        var root = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, "TraceLoop", "ledgers");
    }

    public static bool IsLedger(string dir) => File.Exists(Path.Combine(dir, "ledger.yml"));

    /// <returns>見つかった台帳のフォルダ。見つからなければ null と、利用者に見せる理由。</returns>
    public static (string? Dir, string? Problem) Resolve(string? flag, string? env, string cwd, string? localAppData = null)
    {
        if (!string.IsNullOrWhiteSpace(flag)) return Check(flag, "--ledger");
        if (!string.IsNullOrWhiteSpace(env)) return Check(env, EnvName);
        if (IsLedger(cwd)) return (Path.GetFullPath(cwd), null);
        var baseDir = DefaultBase(localAppData);
        var candidates = Directory.Exists(baseDir) ? Directory.EnumerateDirectories(baseDir).Where(IsLedger).OrderBy(p => p, StringComparer.Ordinal).ToList() : [];
        if (candidates.Count == 1) return (candidates[0], null);
        if (candidates.Count > 1)
            return (null, $"台帳が複数あります。--ledger で指定してください: {string.Join("、", candidates.Select(Path.GetFileName))}（{baseDir}）");
        return (null, $"台帳が見つかりません。--ledger <フォルダ> で指定するか、環境変数 {EnvName} を設定するか、台帳のフォルダで実行してください（既定の置き場所: {baseDir}）");
    }

    static (string? Dir, string? Problem) Check(string dir, string how)
    {
        var full = Path.GetFullPath(dir);
        if (!Directory.Exists(full)) return (null, $"{how} のフォルダがありません: {full}");
        if (!IsLedger(full)) return (null, $"{how} のフォルダに ledger.yml がありません（台帳ではありません）: {full}");
        return (full, null);
    }
}
