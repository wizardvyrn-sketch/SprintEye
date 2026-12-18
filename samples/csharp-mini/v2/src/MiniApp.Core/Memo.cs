namespace MiniApp.Core;

/// <summary>メモ 1 件（架空のサンプル）。</summary>
public sealed record Memo(string Title, string Body, DateTime At, string[] Tags);
