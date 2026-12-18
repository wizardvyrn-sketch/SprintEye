namespace TraceLoop.Core.Ledger;

/// <summary>
/// 時計を渡されなかったときに使う既定の時計。製品では常に実際の時刻（<see cref="TimeProvider.System"/>）。
/// テストは、起動時に 1 回だけ固定の時刻に差し替える（<c>internal</c>。製品のコードからは変えられない）。実際の日付で結果が変わるテスト
/// （ID の年月 <c>2611</c> の決め打ち・日付の比較）を防ぐため（バグ分析 2026-11-14: 11/14 に 1 件が落ち、12/1 には多数が落ちるはずだった）。
/// </summary>
public static class AmbientClock
{
    public static TimeProvider Default { get; internal set; } = TimeProvider.System;
}
