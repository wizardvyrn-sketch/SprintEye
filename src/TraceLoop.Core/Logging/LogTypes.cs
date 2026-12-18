using System.Security.Cryptography;
using System.Text.RegularExpressions;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Logging;

// ログの項目の値は、この型だけ（spec 08 §8.1.3）。自由な文字列を書く口を持たないので、ソース・協議・Q&A の中身がログに入り込む経路が型で塞がる。
// 作るときに形を検査し、合わなければ例外にする（黙って中身を書くより、バグとして気づく）。

/// <summary>ID（F2611_001・C2611_004-01・Q2611_031-B など）。ID の書式に合うものだけ。</summary>
public readonly record struct LogId
{
    public string Value { get; }
    LogId(string v) => Value = v;
    public static LogId From(string id) => Ids.Any.IsMatch(id) ? new LogId(id) : throw new ArgumentException("ID の書式ではありません");
    public static bool TryFrom(string id, out LogId result) { var ok = Ids.Any.IsMatch(id); result = ok ? new LogId(id) : default; return ok; }
}

/// <summary>エラーコード。契約のエラーコード（05 章 §5.7.3）の閉じた一覧だけ。</summary>
public readonly record struct LogCode
{
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>
    {
        "E_BAD_REQUEST", "E_BUSY", "E_CANCELLED", "E_CONFLICT", "E_DISABLED", "E_INTERNAL", "E_INVALID_PAYLOAD", "E_LEDGER_BUSY",
        "E_LEDGER_INVALID", "E_LEDGER_READONLY", "E_NOT_FOUND", "E_ROOT_UNREACHABLE", "E_TIMEOUT", "E_TOO_LARGE", "E_UNKNOWN_TYPE", "E_VERSION",
    };

    public string Value { get; }
    LogCode(string v) => Value = v;
    public static LogCode From(string code) => Allowed.Contains(code) ? new LogCode(code) : throw new ArgumentException("契約のエラーコードではありません");
    public static bool TryFrom(string code, out LogCode result) { var ok = Allowed.Contains(code); result = ok ? new LogCode(code) : default; return ok; }
}

/// <summary>検査の指摘の種類（<see cref="Diag.Code"/>）。閉じた一覧だけ。</summary>
public readonly record struct LogRule
{
    public static readonly IReadOnlySet<string> Allowed = new HashSet<string>
    {
        "E_YAML", "E_SCHEMA", "E_REF", "E_ID", "E_RULE",
        "W_SCHEMA_NEWER", "W_RETIRED", "W_RELEASE", "W_INPUT", "W_LOCATION", "W_JOURNAL", "W_TMP",
        "I_SEQ", "I_BLOCKED", "I_DECIDED_NOT_STARTED", "I_NO_TEST", "I_NOT_VERIFIED",
        // trace sweep（点検）の指摘の種類
        "S_PARENT_DONE", "S_CHILDREN_DONE", "S_DEFER_EXPIRED", "S_LONG_OPEN", "S_REVIEW_STALE", "S_UNLINKED", "S_ALT_OUTCOME", "S_CR_CLOSED_OPEN_Q", "S_WAIT_STATE", "S_Q_NOT_IN_CR", "S_NO_REFLECT", "S_DECISION_CHANGED", "S_RELATED_DECISION", "S_SCOPE_MISSING", "S_SCOPE_CHANGED", "S_RUN_STALE", "S_SCOPE_NO_HIT", "S_SCOPE_EXCLUDE_NO_HIT", "S_SCOPE_OVERLAP", "S_SCOPE_NOT_ANALYSED",
    };

    public string Value { get; }
    LogRule(string v) => Value = v;
    public static LogRule From(string code) => Allowed.Contains(code) ? new LogRule(code) : throw new ArgumentException("検査の指摘の種類ではありません");
}

/// <summary>ファイル名のみ。パスのフォルダ部分は書かない（顧客のフォルダ構成を出さない）。</summary>
public readonly record struct LogFileName
{
    public string Value { get; }
    LogFileName(string v) => Value = v;
    public static LogFileName Of(string path)
    {
        // 区切りは / と \ の両方（OS が違う PC で作られたパスでも、フォルダ部分を落とす。Path.GetFileName は実行している OS の区切りしか見ない）
        var trimmed = path.TrimEnd('/', '\\');
        var name = trimmed[(trimmed.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.Length is > 0 and <= 128 ? new LogFileName(name) : throw new ArgumentException("ファイル名が空か長すぎます");
    }
}

/// <summary>内容のハッシュ（先頭 12 桁）。送信した内容の記録などに使う。内容は書かない。</summary>
public readonly record struct LogHash
{
    public string Value { get; }
    LogHash(string v) => Value = v;
    public static LogHash Of(byte[] content) => new(Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()[..12]);
}

/// <summary>識別子のみの参照（op:3f9a1c20・コミット ID）。</summary>
public readonly record struct LogRef
{
    static readonly Regex Form = new(@"^(op:[0-9a-f]{8}|[0-9a-f]{7,40})$", RegexOptions.Compiled);
    public string Value { get; }
    LogRef(string v) => Value = v;
    public static LogRef From(string r) => Form.IsMatch(r) ? new LogRef(r) : throw new ArgumentException("識別子の形ではありません");
    public static LogRef Op(string opId) => From($"op:{opId}");
}

/// <summary>例外の型名のみ。例外のメッセージ・スタックは書かない（内容が入り得る）。</summary>
public readonly record struct LogTypeName
{
    public string Value { get; }
    LogTypeName(string v) => Value = v;
    public static LogTypeName Of(Exception e) => new(e.GetType().Name);
}

/// <summary>root の名前（ledger.yml で付ける名前。英字で始まる英数字・_・-）。形に合うものだけ。</summary>
public readonly record struct LogRootName
{
    static readonly Regex Form = new(@"^[A-Za-z][A-Za-z0-9_-]{0,63}$", RegexOptions.Compiled);
    public string Value { get; }
    LogRootName(string v) => Value = v;
    public static LogRootName From(string name) => Form.IsMatch(name) ? new LogRootName(name) : throw new ArgumentException("root 名の形ではありません");
}

/// <summary>要求の種類。CLI の操作名の閉じた一覧。</summary>
public enum LogRequestType { Import, Init, Prompt, Backlog, Report, Check, Config, CrNew, Diag, ScenarioRun, Scan, Impact, Screen, Features, Qa, Item, Sweep, Verify, Bridge, Unknown }

public enum LogOutcome { Ok, Error, Cancelled }
public enum LogBridgeKind { Query, Command, Job, None }
public enum LogInputLevel { Good, Degraded, Poor }
public enum LogLockOutcome { Acquired, Busy }
public enum LogRecoverAction { RollForward, Discard }
public enum LogOpType { Import, CrClose, CrCancel, ItemVerify, CrNew, ImpactRun, Screen, FeatureNew, FeatureRename, QaImport, QaDecide, QaAnswer, QaProceed, QaDefer, QaWithdraw, QaReopen, QaAlt, QaRelate, QaResolveBy, QaAdd, QaReflect, ItemReconfirm, QaLink, QaWait, QaRelease, ItemAdd, ItemStatus, CrStatus, FeatureScope, CrReopen, ItemBulk, ScreenUndo }
public enum LogLevel { Info, Warn, Error }
public enum LogStaleAction { Refresh, Rebuild }
public enum LogSource { Cli, App, Ui, Worker }
public enum LogOs { Windows, Linux, Macos, Other }
