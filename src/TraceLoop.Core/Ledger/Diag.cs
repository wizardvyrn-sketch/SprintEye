namespace TraceLoop.Core.Ledger;

public enum Severity { Error, Warning, Info }

/// <summary>
/// 検査の指摘 1 件。<see cref="Code"/> は種類（E_YAML 読めない／E_SCHEMA 項目の誤り／E_REF 存在しない ID／E_ID ID の食い違い／E_RULE 規則違反／
/// W_*・I_* は警告・情報）。メッセージには ID・項目名・パスだけを入れ、題名・本文など記録の中身は入れない（spec 08 §8.1）。
/// </summary>
public sealed record Diag(Severity Severity, string Code, string File, string Path, int Line, string Message)
{
    public string Where => Line > 0 ? $"{File}:{Line}" : File;
    public override string ToString() => $"{Where}: {(Path.Length > 0 ? Path + ": " : "")}{Message}";
}
