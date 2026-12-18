namespace TraceLoop.Core.Ledger;

/// <summary>
/// 故障の注入（テスト・シナリオ用）で「その場でプロセスが落ちた」ことを表す。<see cref="LedgerFileStore.StepHook"/> が投げる。
/// 通常の例外処理（内部エラーの記録など）を通さず、そのまま呼び出し元（シナリオの実行など）まで届く。
/// </summary>
public sealed class SimulatedCrashException(string stopPoint) : Exception($"故障の注入: {stopPoint} で停止")
{
    public string StopPoint { get; } = stopPoint;
}
