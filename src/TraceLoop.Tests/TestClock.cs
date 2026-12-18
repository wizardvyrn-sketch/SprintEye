using System.Runtime.CompilerServices;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>
/// テスト全体の既定の時計を固定する（2026-11-08 10:00 +09:00）。時計を渡さない操作（<c>new LedgerSession(dir)</c>・CLI・画面の要求）が、
/// 実際の日付で結果を変えないようにする。ID の年月は常に <c>2611</c>。時刻を進めたいテストは、自分の時計を明示して渡す。
/// </summary>
static class TestClock
{
    public static readonly DateTimeOffset Now = new(2026, 11, 8, 10, 0, 0, TimeSpan.FromHours(9));
    public const string Yymm = "2611";

    sealed class Fixed : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("test", Now.Offset, "test", "test");
    }

    [ModuleInitializer]
    internal static void Init() => AmbientClock.Default = new Fixed();
}
