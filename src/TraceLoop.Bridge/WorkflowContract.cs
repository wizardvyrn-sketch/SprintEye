namespace TraceLoop.Bridge;

// ワークフロー（「はじめる」。台帳の作成 → 別の Claude への指示 → 取り込みファイルの検査 → 取り込み → 確認）の入出力の型（spec 05 §5.9）。
// 型の正本は C#（TypeScript に生成される）。ログには件数・ファイル名しか書かない（08 章）。線の上の名前は camelCase。

public sealed record WfLedgerRef { public required string Dir { get; init; } public required string System { get; init; } }
public sealed record WfRootInfo { public required string Name { get; init; } public string? Path { get; init; } public required bool Reachable { get; init; } }
/// <summary>取り込みで入った記録の件数（<c>import_key</c> を持つもの）。</summary>
public sealed record WfCounts { public required int Features { get; init; } public required int Changes { get; init; } public required int Items { get; init; } public required int Questions { get; init; } }
public sealed record WfState
{
    /// <summary>いま開いている台帳（無ければ null。はじめての起動）。</summary>
    public string? Ledger { get; init; }
    public string? System { get; init; }
    public required List<WfRootInfo> Roots { get; init; }
    /// <summary>既定の置き場所にある台帳（「開く」の候補）。</summary>
    public required List<WfLedgerRef> Ledgers { get; init; }
    public required WfCounts Imported { get; init; }
    public required int Features { get; init; }
    public required int Changes { get; init; }
    public required string Version { get; init; }
}

public sealed record WfInitRequest { public required string System { get; init; } public required string RootPath { get; init; } public string? RootName { get; init; } public string? User { get; init; } }
public sealed record WfOpenRequest { public required string Dir { get; init; } }
public sealed record WfLedgerResult { public required string Ledger { get; init; } public required string System { get; init; } }

public sealed record WfPromptRequest { public required string Kind { get; init; } public required List<string> ManualFiles { get; init; } public string? OutFile { get; init; } public required List<string> Viewpoints { get; init; } public string? Source { get; init; } }
public sealed record WfPromptResult { public required string Text { get; init; } public required string FileName { get; init; } public required string OutFile { get; init; } }

public sealed record WfCheckRequest { public required string File { get; init; } }
public sealed record WfDiag { public required string Severity { get; init; } public required string Code { get; init; } public required string Path { get; init; } public required int Line { get; init; } public required string Message { get; init; } }
public sealed record WfRef { public required string Kind { get; init; } public required string Key { get; init; } public required string Id { get; init; } public required string Label { get; init; } }
public sealed record WfCheckResult
{
    public required string FileName { get; init; }
    public required List<WfDiag> Diags { get; init; }
    public required int Errors { get; init; }
    public required int Warnings { get; init; }
    /// <summary>ファイルの内容の件数（形を読めたとき）。</summary>
    public WfCounts? Contents { get; init; }
    /// <summary>取り込むと増えるもの（エラーが無いときだけ）。</summary>
    public required List<WfRef> Created { get; init; }
    public required List<WfRef> Skipped { get; init; }
    public required bool Importable { get; init; }
}
public sealed record WfImportRequest { public required string File { get; init; } }
public sealed record WfImportResult { public required List<WfRef> Created { get; init; } public required List<WfRef> Skipped { get; init; } }

// ---- 窓（ホスト）の機能: ダイアログ・クリップボード。画面はパスを手入力せず、これで選ぶ ----
/// <summary><c>Purpose</c> は何を選ぶか（source / manual / package）。ダイアログの題名・絞り込みを決める。</summary>
public sealed record HostPickFolderRequest { public required string Purpose { get; init; } }
public sealed record HostPickFilesRequest { public required string Purpose { get; init; } public required bool Multi { get; init; } }
public sealed record HostPathResult { public string? Path { get; init; } }
public sealed record HostPathsResult { public required List<string> Paths { get; init; } }
public sealed record HostCopyRequest { public required string Text { get; init; } }
public sealed record HostSaveRequest { public required string SuggestedName { get; init; } public required string Text { get; init; } }

/// <summary>窓が提供する機能。Bridge は OS に依存しないので、窓（WPF）が実装して渡す（テスト・自己検査は代役を渡す）。</summary>
public interface IHostServices
{
    Task<string?> PickFolderAsync(string purpose, CancellationToken ct);
    Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct);
    Task<bool> CopyTextAsync(string text, CancellationToken ct);
    /// <returns>保存したパス。やめたら null。</returns>
    Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct);
}
