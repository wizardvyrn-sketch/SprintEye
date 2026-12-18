using System.Text;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>書き込みの規則（spec 03 §3.6.13、R-04）。試作 ledger-write-spike の確認項目を、製品のコードで自動テストにしたもの。</summary>
public class LedgerFileStoreTests
{
    sealed class SimulatedCrash : Exception { }

    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);
    static string Read(string dir, string rel) => File.ReadAllText(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));

    static readonly Dictionary<string, string> Seed = new()
    {
        ["seq.yml"] = "counters: 1\n", ["features/F1.yml"] = "id: F1\nstatus: active\n", ["features/F2.yml"] = "id: F2\nstatus: active\n",
        ["features/F3.yml"] = "id: F3\n", ["changes/C1.yml"] = "id: C1\nrefs: F2\n",
    };
    static readonly Dictionary<string, string?> Target = new()
    {
        ["seq.yml"] = "counters: 2\n", ["features/F4.yml"] = "id: F4\n", ["features/F2.yml"] = "id: F2\nstatus: merged\nmerged_into: F4\n",
        ["changes/C1.yml"] = "id: C1\nrefs: F4\n", ["features/F3.yml"] = null,
    };

    static Dictionary<string, string> State(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
            .Where(r => !r.StartsWith("journal") && r is not (".lock" or ".lock.info"))
            .ToDictionary(r => r, r => Read(dir, r));

    static List<FileChange> Changes(string dir) => [.. Target.Select(kv => new FileChange(kv.Key, kv.Value is null ? null : B(kv.Value),
        File.Exists(Path.Combine(dir, kv.Key.Replace('/', Path.DirectorySeparatorChar))) ? LedgerFileStore.HashOf(File.ReadAllBytes(Path.Combine(dir, kv.Key.Replace('/', Path.DirectorySeparatorChar)))) : null))];

    [Fact]
    public void Crash_at_every_step_leaves_all_or_nothing_and_no_debris()
    {
        var expectedNew = new Dictionary<string, string>(Seed);
        foreach (var (k, v) in Target) { if (v is null) expectedNew.Remove(k); else expectedNew[k] = v; }
        int points = 0;
        for (int crashAt = 0; ; crashAt++)
        {
            using var l = new TempLedger(withBase: false);
            foreach (var (k, v) in Seed) l.Write(k, v);
            int step = 0; string label = "";
            var store = new LedgerFileStore(l.Dir) { StepHook = s => { if (step++ == crashAt) { label = s; throw new SimulatedCrash(); } } };
            var changes = Changes(l.Dir);
            try { store.Apply(changes); }
            catch (SimulatedCrash)
            {
                bool committed = store.Committed;
                new LedgerFileStore(l.Dir).Recover();   // 再起動を模す
                var state = State(l.Dir);
                var expected = committed ? expectedNew : Seed;
                Assert.True(state.Count == expected.Count && state.All(kv => expected.TryGetValue(kv.Key, out var v) && v == kv.Value),
                    $"停止点 {crashAt}（{label}）: {(committed ? "確定後なのに全部は反映されていない" : "確定前なのに反映された、または中途半端")}");
                Assert.False(Directory.Exists(Path.Combine(l.Dir, "journal")) && Directory.EnumerateFileSystemEntries(Path.Combine(l.Dir, "journal")).Any(), $"停止点 {crashAt}: ジャーナルが残った");
                Assert.Empty(Directory.EnumerateFiles(l.Dir, "*.tmp", SearchOption.AllDirectories));
                points = crashAt + 1;
                continue;
            }
            Assert.Equal(expectedNew, State(l.Dir));   // 最後の 1 回は落ちずに完了する
            break;
        }
        Assert.True(points >= 14, $"停止点が少なすぎる（{points}）。手順を増減したなら期待値を見直す");
    }

    [Fact]
    public void Changed_file_since_read_is_not_overwritten()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("a.yml", "v1\n");
        var read = File.ReadAllBytes(Path.Combine(l.Dir, "a.yml"));
        l.Write("a.yml", "手で編集\n");
        var e = Assert.Throws<LedgerConflictException>(() => new LedgerFileStore(l.Dir).Apply([new FileChange("a.yml", B("v2\n"), LedgerFileStore.HashOf(read))]));
        Assert.Equal("E_CONFLICT", e.Code);
        Assert.False(e.Retryable);
        Assert.Equal("手で編集\n", Read(l.Dir, "a.yml"));
    }

    [Fact]
    public void New_file_conflicts_when_the_name_already_exists()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("b.yml", "他が先に作った\n");
        Assert.Throws<LedgerConflictException>(() => new LedgerFileStore(l.Dir).Apply([new FileChange("b.yml", B("新規\n"), null)]));
        Assert.Equal("他が先に作った\n", Read(l.Dir, "b.yml"));
    }

    [Fact]
    public void Unchanged_content_is_not_written()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("a.yml", "same\n");
        var path = Path.Combine(l.Dir, "a.yml");
        File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var r = new LedgerFileStore(l.Dir).Apply([new FileChange("a.yml", B("same\n"), LedgerFileStore.HashOf(File.ReadAllBytes(path)))]);
        Assert.True(r.NoOp);
        Assert.Equal(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(path));
        Assert.False(Directory.Exists(Path.Combine(l.Dir, "journal")));
    }

    [Fact]
    public void Held_lock_reports_busy_with_the_holder()
    {
        using var l = new TempLedger(withBase: false);
        Directory.CreateDirectory(l.Dir);
        using var held = new FileStream(Path.Combine(l.Dir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(Path.Combine(l.Dir, ".lock.info"), "{\"user\":\"alice\",\"machine\":\"PC1\",\"pid\":1234,\"at\":\"2026-11-07T10:00:00\"}");
        var e = Assert.Throws<LedgerBusyException>(() => new LedgerFileStore(l.Dir) { LockTimeoutMs = 200 }.Apply([new FileChange("x.yml", B("x\n"), null)]));
        Assert.Equal("E_LEDGER_BUSY", e.Code);
        Assert.True(e.Retryable);
        Assert.Contains("alice", e.Holder);
        Assert.Contains("1234", e.Holder);
    }

    [Fact]
    public async Task Concurrent_writers_do_not_lose_updates()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("counter.yml", "0\n");
        int conflicts = 0;
        var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var store = new LedgerFileStore(l.Dir) { LockTimeoutMs = 20000 };
            for (int done = 0; done < 25;)
            {
                byte[] read;   // ロックの外で読む（画面が開いたときに読むのと同じ。製品の読み方 SharedIo と同じく、書き込み側の入れ替えを妨げない開き方で）
                using (var fs = new FileStream(Path.Combine(l.Dir, "counter.yml"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { read = new byte[fs.Length]; fs.ReadExactly(read); }
                var v = int.Parse(Encoding.UTF8.GetString(read).Trim());
                try { store.Apply([new FileChange("counter.yml", B($"{v + 1}\n"), LedgerFileStore.HashOf(read))]); done++; }
                catch (LedgerConflictException) { Interlocked.Increment(ref conflicts); }
            }
        })).ToArray();
        await Task.WhenAll(tasks);
        Assert.Equal("100\n", Read(l.Dir, "counter.yml"));
        Assert.False(Directory.Exists(Path.Combine(l.Dir, "journal")) && Directory.EnumerateFileSystemEntries(Path.Combine(l.Dir, "journal")).Any());
    }

    [Fact]
    public void Committed_journal_is_rolled_forward_by_the_next_operation()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("a.yml", "old\n");
        var store = new LedgerFileStore(l.Dir) { StepHook = s => { if (s == "committed") throw new SimulatedCrash(); } };
        Assert.Throws<SimulatedCrash>(() => store.Apply([new FileChange("a.yml", B("new\n"), LedgerFileStore.HashOf(B("old\n")))]));
        Assert.Equal("old\n", Read(l.Dir, "a.yml"));   // 確定したが、まだ反映されていない
        var r = new LedgerFileStore(l.Dir).Apply([new FileChange("b.yml", B("b\n"), null)]);   // 次の操作が先に復旧する
        Assert.Equal(1, r.Recovered);
        Assert.Equal("new\n", Read(l.Dir, "a.yml"));
    }

    [Fact]
    public void Uncommitted_journal_is_discarded()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("a.yml", "old\n");
        var store = new LedgerFileStore(l.Dir) { StepHook = s => { if (s == "manifest") throw new SimulatedCrash(); } };
        Assert.Throws<SimulatedCrash>(() => store.Apply([new FileChange("a.yml", B("new\n"), LedgerFileStore.HashOf(B("old\n")))]));
        Assert.Equal(1, new LedgerFileStore(l.Dir).Recover());
        Assert.Equal("old\n", Read(l.Dir, "a.yml"));
    }

    [Fact]
    public void Backup_copies_targets_and_keeps_the_latest_ten()
    {
        using var l = new TempLedger(withBase: false);
        l.Write("a.yml", "v0\n");
        int t = 0;
        var store = new LedgerFileStore(l.Dir) { BackupName = "import", Now = () => new DateTimeOffset(2026, 11, 7, 10, 0, t++, TimeSpan.Zero) };
        for (int i = 1; i <= 12; i++)
        {
            var cur = File.ReadAllBytes(Path.Combine(l.Dir, "a.yml"));
            store.Apply([new FileChange("a.yml", B($"v{i}\n"), LedgerFileStore.HashOf(cur))]);
        }
        var backups = Directory.GetDirectories(Path.Combine(l.Dir, "backup")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(10, backups.Count);
        Assert.EndsWith("-import", backups[0]);
        Assert.Equal("v11\n", File.ReadAllText(Path.Combine(l.Dir, "backup", backups[^1]!, "a.yml")));   // 直前の内容が控えられている
    }
}
