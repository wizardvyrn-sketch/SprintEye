using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceLoop.Bridge;

/// <summary>
/// 画面(JS)と C# の契約 v1(R-09、spec 05 §5.7)の型。**型の正本は C#**: ここと Bridge の登録(Query/Command/Job)から
/// TypeScript の型を生成する(gen-ts)ので、二重管理にならない。線の上の名前は camelCase。
/// </summary>
public static class Contract
{
    public const string Version = "1.0";            // major が違えば E_VERSION。minor は追加のみ(互換)
    public const int MaxMessageBytes = 16 * 1024 * 1024;
    public const int ProgressIntervalMs = 2000;      // 長い処理は少なくともこの間隔で進捗(ハートビート)を送る

    // 既定の時間切れ(deadlineMs を省略したとき)。0 = 時間切れなし(ジョブ。ハートビートの途絶で見張る)
    public static int DefaultDeadlineMs(Kind k) => k switch { Kind.Query => 10_000, Kind.Command => 30_000, _ => 0 };

    public static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,   // 未知のキーは拒否(型の取り違えを早く見つける)
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

/// <summary>操作の種類。並行の規則と時間切れの既定が違う。</summary>
public enum Kind
{
    Query,     // 読み取り。並行に走ってよい。台帳を変えない
    Command,   // 台帳への書き込み 1 操作 = 1 トランザクション(03 章 §3.6.13)。C# 側で 1 本ずつ順に実行。コミット点以降は中断できない
    Job,       // 長い処理(スキャン・洗い出し)。同時に 1 つだけ。進捗を送り、中断できる。YAML は書かない
}

/// <summary>エラーの種類(安定した識別子)。台帳の語ではなく内部の識別子なので英語。</summary>
public static class Codes
{
    public const string BadRequest = "E_BAD_REQUEST";           // 包みの形が違う(JSON でない・id や type が無い・id が使用中)
    public const string UnknownType = "E_UNKNOWN_TYPE";
    public const string InvalidPayload = "E_INVALID_PAYLOAD";   // payload の形・必須・未知のキー。details.path
    public const string Version = "E_VERSION";                  // 契約の major が違う。details.server / client
    public const string Internal = "E_INTERNAL";                // 想定外の例外。details.ref をログと突き合わせる。内容は出さない
    public const string Cancelled = "E_CANCELLED";
    public const string Timeout = "E_TIMEOUT";                  // deadlineMs 超過(C# 側)。画面側の時間切れは source: "ui"
    public const string Busy = "E_BUSY";                        // 同時に 1 つの操作(ジョブ)が実行中。details.running
    public const string TooLarge = "E_TOO_LARGE";               // 結果が上限(16 MB)超。details.bytes。ページ分けを使う
    public const string LedgerBusy = "E_LEDGER_BUSY";           // 台帳のロックを別の操作が保持(03 章 §3.6.13)。再試行してよい
    public const string Conflict = "E_CONFLICT";                // 読んだ時点から YAML が変わっていた(CAS 不一致)。details.changed(ID の一覧)
    public const string LedgerReadOnly = "E_LEDGER_READONLY";   // ledger.yml の schema がこのツールより新しい
    public const string LedgerInvalid = "E_LEDGER_INVALID";     // 検証に通らない書き込み。details.violations(件数と ID)
    public const string NotFound = "E_NOT_FOUND";               // 参照 ID が台帳に無い
    public const string Disabled = "E_DISABLED";                // 外部送信などが設定で OFF(02 章 §2.3)
    public const string RootUnreachable = "E_ROOT_UNREACHABLE"; // root のフォルダに届かない

    /// <summary>再試行して意味があるか(画面の既定の動作の根拠)。Conflict は読み直してから、Timeout・Busy は利用者の判断。</summary>
    public static bool Retryable(string code) => code is Busy or LedgerBusy;
}

/// <summary>契約のエラー。message は人が読む短文で、ソース・協議・Q&A の内容を入れない(08 章 §8.1)。details も同じ。</summary>
public class BridgeException(string code, string message, object? details = null) : Exception(message)
{
    public string Code { get; } = code;
    public object? Details { get; } = details;
}

// ---- メッセージ(型の正本。TypeScript に生成される) ----

/// <summary>最初の要求。画面の読み込み直し(再 hello)で、前のページの実行中の要求はすべて中断される。</summary>
public sealed record HelloRequest { public required string Contract { get; init; } public string? Ui { get; init; } }
public sealed record HelloResult
{
    public required string Contract { get; init; }
    public required string App { get; init; }
    public required string LedgerSchema { get; init; }
    public required List<string> Types { get; init; }           // 登録されている要求の種類
    public required HelloLimits Limits { get; init; }
}
public sealed record HelloLimits { public required int MaxMessageBytes { get; init; } public required int ProgressIntervalMs { get; init; } public required int QueryDeadlineMs { get; init; } public required int CommandDeadlineMs { get; init; } }

public sealed record CancelRequest { public required string Target { get; init; } }
public sealed record CancelResult { public required bool Cancelled { get; init; } public string? Reason { get; init; } }   // 既に終わった・コミット点を過ぎた = false

public sealed record Empty { }
public sealed record PingRequest { public string? Text { get; init; } }
public sealed record PingResult { public string? Echo { get; init; } public required long ServerTicks { get; init; } }

/// <summary>進捗は件数だけ(名前・内容は入れない)。</summary>
public sealed record Progress { public required string Phase { get; init; } public required int Done { get; init; } public int? Total { get; init; } }
