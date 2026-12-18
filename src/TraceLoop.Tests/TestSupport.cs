using System.Text;

namespace TraceLoop.Tests;

static class TestSupport
{
    /// <summary>リポジトリのルート（samples/ がある場所）を実行ファイルの場所から上へたどって探す。</summary>
    public static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "samples", "ledger-focuscoach"))) return d.FullName;
        throw new InvalidOperationException("リポジトリのルートが見つかりません");
    }

    public static string SampleLedger => Path.Combine(RepoRoot(), "samples", "ledger-focuscoach");
}

/// <summary>テスト用の一時の台帳フォルダ。破棄で消える。</summary>
sealed class TempLedger : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "traceloop-test-" + Guid.NewGuid().ToString("N")[..8]);

    public const string LedgerYml = "schema: 1\nsystem: \"Test\"\nmode: \"単独\"\nroots:\n  - name: \"app\"\n    scm: \"git\"\n    lang: [\"csharp\"]\n";
    public const string Stamp = "created: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n";

    public TempLedger(bool withBase = true)
    {
        Directory.CreateDirectory(Dir);
        if (withBase) Write("ledger.yml", LedgerYml);
    }

    public TempLedger Write(string rel, string content)
    {
        var path = Path.Combine(Dir, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return this;
    }

    public TempLedger Feature(string id, string extra = "") => Write($"features/{id}.yml", $"id: \"{id}\"\nname: \"機能\"\nstatus: \"有効\"\n{extra}{Stamp}");

    public TempLedger Seq(string counters) => Write("seq.yml", $"counters:\n{counters}");

    public void Dispose()
    {
        try { Directory.Delete(Dir, true); } catch (IOException) { /* 後始末の失敗はテストの失敗にしない */ }
    }
}

/// <summary>
/// 架空の台帳（samples/ の題材）の ID は 2026-11 の登録月（F2611_… / Q2611_…）。新しい ID の月は書き込みの時計で決まるので、
/// 時計をその月に止めて、実行した月によらず同じ ID になるようにする（2026-12 に月が変わって 15 件のテストが落ちた。0.66A で直した）。
/// </summary>
sealed class FixtureClock : TimeProvider
{
    /// <summary>2026-11-08（題材のテストの「今日」）から、読むたびに 1 秒進む共有の時計（同じ時刻の 2 つの記録の前後が決まらない、を避ける。数十万回読んでも月はまたがない）。</summary>
    public static readonly FixtureClock Nov2026 = new(new DateTimeOffset(2026, 11, 8, 9, 0, 0, TimeSpan.FromHours(9)));
    readonly DateTimeOffset _start;
    long _ticks;
    FixtureClock(DateTimeOffset start) => _start = start;
    public override DateTimeOffset GetUtcNow() => _start.ToUniversalTime().AddSeconds(Interlocked.Increment(ref _ticks));
}

