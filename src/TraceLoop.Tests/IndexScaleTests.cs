using System.Diagnostics;
using System.Text;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>
/// 規模（データサイズ）の確認。合成の台帳（<see cref="LedgerGenerator"/>）で、索引の作成・差分の更新・変化なしの確認・検査（check）の所要と、DB の大きさを測る。
/// CI では 2,000 ファイルの軽い版だけ（遅くなったらすぐ気づく上限つき）。<c>TRACELOOP_BENCH=1</c> で 1k〜50k の測定を行い、結果を
/// <c>TRACELOOP_BENCH_OUT</c>（既定は一時フォルダの traceloop-bench.md）に書く。結果は docs/review/index-sizing-2026-11-07.md。
/// </summary>
public class IndexScaleTests
{
    static string Dir() => Path.Combine(Path.GetTempPath(), "traceloop-scale-" + Guid.NewGuid().ToString("N")[..8]);
    static void Rm(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }

    sealed record Row(int Files, long YamlBytes, long GenMs, long RebuildMs, long NoChangeMs, long Incr100Ms, long DbBytes, long LoadCheckMs, long LoadMemMb, double FindMs, double BacklinksMs, string Breakdown);

    static long Median(Func<long> f, int n = 5) { var xs = Enumerable.Range(0, n).Select(_ => f()).Order().ToList(); return xs[n / 2]; }

    static Row Measure(int files)
    {
        var d = Dir();
        var sw = Stopwatch.StartNew();
        int actual = LedgerGenerator.Generate(d, files);
        var gen = sw.ElapsedMilliseconds;
        var yamlBytes = Directory.EnumerateFiles(d, "*.yml", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

        var index = new LedgerIndex(d);
        sw.Restart();
        var r = index.Refresh();
        var rebuild = sw.ElapsedMilliseconds;
        Assert.Equal(IndexAction.Rebuild, r.Action);
        Assert.Equal(0, r.Unreadable);

        var noChange = Median(() => { var s = Stopwatch.StartNew(); var x = index.Refresh(); Assert.Equal(IndexAction.None, x.Action); return s.ElapsedMilliseconds; });

        // 100 ファイルを書き換える（中身が変わる）→ 差分の更新
        var changed = Directory.EnumerateFiles(Path.Combine(d, "tests"), "*.yml").Take(100).ToList();
        foreach (var f in changed) File.AppendAllText(f, "notes: \"差分の測定\"\n");
        sw.Restart();
        var inc = index.Refresh();
        var incr = sw.ElapsedMilliseconds;
        Assert.Equal(changed.Count, inc.Changed);

        var st = index.Stats();
        string breakdown;
        {
            // 内訳: DB を複製して全文検索の表を落とし、詰め直した大きさとの差を「全文検索の分」とする（dbstat が使えない環境でも測れる）
            var copy = index.DbPath + ".copy";
            File.Copy(index.DbPath, copy, true);
            using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={copy};Pooling=False"))
            {
                c.Open();
                foreach (var sql in new[] { "pragma wal_checkpoint(truncate)", "drop table search", "drop table search_map", "vacuum" }) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
            }
            var without = new FileInfo(copy).Length;
            File.Delete(copy);
            breakdown = $"全文検索 {(st.DbBytes - without) / 1024.0 / 1024:0.0}・それ以外（記録・つながり・ファイルの控え・索引）{without / 1024.0 / 1024:0.0}";
        }

        // check の経路: 全部を読んで型付きのモデルにし、整合性を検査する
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var memBefore = GC.GetTotalMemory(true);
        sw.Restart();
        var snap = LedgerStore.Load(d);
        var diags = LedgerValidator.Validate(snap);
        var loadCheck = sw.ElapsedMilliseconds;
        var memMb = (GC.GetTotalMemory(true) - memBefore) / 1024 / 1024;
        Assert.DoesNotContain(diags, x => x.Severity == Severity.Error);
        GC.KeepAlive(snap);

        sw.Restart();
        for (int i = 0; i < 50; i++) index.Find("再開カード");
        var find = sw.Elapsed.TotalMilliseconds / 50;
        sw.Restart();
        for (int i = 0; i < 50; i++) index.Backlinks($"F2611_{i + 1:D5}");
        var back = sw.Elapsed.TotalMilliseconds / 50;

        Rm(d);
        return new Row(actual, yamlBytes, gen, rebuild, noChange, incr, st.DbBytes, loadCheck, memMb, find, back, breakdown);
    }

    [Fact]
    public void Two_thousand_files_stay_within_generous_bounds()
    {
        var row = Measure(2000);
        Assert.InRange(row.NoChangeMs, 0, 1500);        // 変化なしの確認（毎回のコマンドの先頭）は 1.5 秒以内（実測は 100 ms 台）
        Assert.InRange(row.Incr100Ms, 0, 5000);
        Assert.InRange(row.RebuildMs, 0, 60000);
        Assert.True(row.DbBytes < 8L * 1024 * 1024, $"DB が大きすぎる: {row.DbBytes}");   // 2,000 ファイルで 8 MB 未満
    }

    [Fact]
    public void Benchmark_when_requested()
    {
        if (Environment.GetEnvironmentVariable("TRACELOOP_BENCH") != "1") return;
        var sizes = (Environment.GetEnvironmentVariable("TRACELOOP_BENCH_SIZES") ?? "1000,5000,20000,50000").Split(',').Select(int.Parse).ToList();
        var sb = new StringBuilder();
        sb.AppendLine($"測定日時 {DateTime.Now:yyyy-MM-dd HH:mm}・{Environment.ProcessorCount} コア・{System.Runtime.InteropServices.RuntimeInformation.OSDescription}");
        sb.AppendLine();
        sb.AppendLine("| YAML ファイル数 | YAML 合計 | 全体の再構築 | 変化なしの確認（中央値） | 100 件変更の更新 | DB の大きさ | DB / YAML | check（読み込み+検査） | check のメモリ増 | 検索（1 回） | 逆向きの参照（1 回） |");
        sb.AppendLine("|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        var breakdownLines = new List<string>();
        foreach (var n in sizes)
        {
            var r = Measure(n);
            breakdownLines.Add($"- {r.Files:N0} ファイルの DB の内訳（MB）: {r.Breakdown}");
            sb.AppendLine($"| {r.Files:N0} | {r.YamlBytes / 1024.0 / 1024:0.0} MB | {r.RebuildMs:N0} ms | {r.NoChangeMs:N0} ms | {r.Incr100Ms:N0} ms | {r.DbBytes / 1024.0 / 1024:0.0} MB | {(double)r.DbBytes / r.YamlBytes:0.00} | {r.LoadCheckMs:N0} ms | {r.LoadMemMb:N0} MB | {r.FindMs:0.0} ms | {r.BacklinksMs:0.00} ms |");
        }
        sb.AppendLine();
        foreach (var line in breakdownLines) sb.AppendLine(line);
        var path = Environment.GetEnvironmentVariable("TRACELOOP_BENCH_OUT") ?? Path.Combine(Path.GetTempPath(), "traceloop-bench.md");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
