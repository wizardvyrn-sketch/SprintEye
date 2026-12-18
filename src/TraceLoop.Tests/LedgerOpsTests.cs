using System.Diagnostics;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

public class LedgerOpsTests
{
    sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("jst", TimeSpan.FromHours(9), "JST", "JST");
    }

    static FixedTime Nov(int day = 7) => new(new DateTimeOffset(2026, 11, day, 10, 30, 0, TimeSpan.FromHours(9)));

    static TempLedger Ledger() => new TempLedger().Write("local.yml", "user:\n  name: \"sample-user\"\n");

    static List<Diag> Errors(string dir) => [.. LedgerValidator.Check(LedgerStore.Load(dir)).Where(d => d.Severity == Severity.Error)];

    [Fact]
    public void Cr_new_writes_the_file_and_the_sequence_in_one_operation()
    {
        using var l = Ledger();
        var cr = LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov(), () => "ab12cd34"), "再開カードの文言を見直す", "背景", null);
        Assert.Equal("C2611_001", cr.Id);
        var snap = LedgerStore.Load(l.Dir);
        var c = snap.ChangeRequests["C2611_001"];
        Assert.Equal(CrStatus.Filed, c.Status);
        Assert.Equal("再開カードの文言を見直す", c.Title);
        Assert.Equal("sample-user", c.Created!.By);
        Assert.Equal("2026-11-07T10:30:00+09:00", c.Created.At);
        var h = Assert.Single(c.History);
        Assert.Equal("op:ab12cd34", h.Ref);
        Assert.Equal(HistoryCause.Manual, h.Cause);
        Assert.Null(h.From);
        Assert.Equal(1, snap.Seq!.Counters["C"]["2611"]);
        Assert.Empty(Errors(l.Dir));
    }

    [Fact]
    public void Ids_increase_and_restart_each_month()
    {
        using var l = Ledger();
        var time = Nov();
        var session = new LedgerSession(l.Dir, time);
        Assert.Equal("C2611_001", LedgerOps.RegisterChangeRequest(session, "a").Id);
        Assert.Equal("C2611_002", LedgerOps.RegisterChangeRequest(session, "b").Id);
        time.Now = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(9));
        Assert.Equal("C2612_001", LedgerOps.RegisterChangeRequest(session, "c").Id);
        var seq = LedgerStore.Load(l.Dir).Seq!;
        Assert.Equal(2, seq.Counters["C"]["2611"]);
        Assert.Equal(1, seq.Counters["C"]["2612"]);
        Assert.Empty(Errors(l.Dir));
    }

    [Fact]
    public void Existing_ids_beat_a_stale_sequence_file()
    {
        using var l = Ledger();
        l.Seq("  C:\n    \"2611\": 0\n");
        l.Write("changes/C2611_005.yml", "id: \"C2611_005\"\ntitle: \"t\"\nstatus: \"起票\"\n" + TempLedger.Stamp);
        Assert.Equal("C2611_006", LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "x").Id);
    }

    [Fact]
    public void Missing_sequence_file_is_rebuilt_without_reusing_ids()
    {
        using var l = Ledger();
        l.Feature("F2611_007");
        var id = LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "x", null, "F2611_007").Id;
        Assert.Equal("C2611_001", id);
        Assert.True(File.Exists(Path.Combine(l.Dir, "seq.yml")));
        // 作り直した seq は、今回払い出した番号と、台帳にある他の ID の最大値を含む
        var seq = LedgerStore.Load(l.Dir).Seq!;
        Assert.Equal(1, seq.Counters["C"]["2611"]);
        Assert.Equal(7, seq.Counters["F"]["2611"]);
        Assert.Empty(Errors(l.Dir));
    }

    [Fact]
    public void Start_feature_is_recorded_and_unknown_feature_is_rejected_without_writing()
    {
        using var l = Ledger().Seq("  C:\n    \"2611\": 0\n").Feature("F2611_001");
        var cr = LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "x", null, "F2611_001");
        Assert.Equal("F2611_001", Assert.Single(LedgerStore.Load(l.Dir).ChangeRequests[cr.Id].Starts).Feature);

        var before = Directory.EnumerateFiles(l.Dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock") && !f.EndsWith(".lock.info")).Order().ToList();
        var seqBefore = File.ReadAllText(Path.Combine(l.Dir, "seq.yml"));
        Assert.Throws<LedgerRequestException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "y", null, "F2611_099"));
        Assert.Throws<LedgerRequestException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "y", null, "not-an-id"));
        Assert.Throws<LedgerRequestException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "  "));
        Assert.Equal(before, Directory.EnumerateFiles(l.Dir, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock") && !f.EndsWith(".lock.info")).Order().ToList());
        Assert.Equal(seqBefore, File.ReadAllText(Path.Combine(l.Dir, "seq.yml")));
    }

    [Fact]
    public void State_after_the_operation_is_validated_before_anything_is_written()
    {
        using var l = Ledger();
        var session = new LedgerSession(l.Dir, Nov());
        var ex = Assert.Throws<LedgerInvalidException>(() => session.Run(TraceLoop.Core.Logging.LogOpType.CrNew, (snap, ctx) =>
        {
            var plan = new OpPlan();
            plan.Put(new ChangeRequest { Id = "C2611_001", Title = "t", Status = CrStatus.Filed, Created = ctx.Stamp, Questions = ["Q2611_099"] });
            return (plan, 0);
        }));
        Assert.Equal("E_LEDGER_INVALID", ex.Code);
        Assert.Contains(ex.Diags, d => d.Code == "E_REF" && d.Message.Contains("Q2611_099"));
        Assert.False(File.Exists(Path.Combine(l.Dir, "changes", "C2611_001.yml")));
    }

    [Fact]
    public void Existing_problems_do_not_block_an_unrelated_write()
    {
        using var l = Ledger();
        l.Write("changes/C2611_001.yml", "id: \"C2611_001\"\ntitle: \"t\"\nstatus: \"起票\"\nquestions: [\"Q2611_099\"]\n" + TempLedger.Stamp);   // もともと壊れている（存在しない Q）
        l.Seq("  C:\n    \"2611\": 1\n");
        Assert.Equal("C2611_002", LedgerOps.RegisterChangeRequest(new LedgerSession(l.Dir, Nov()), "別の件").Id);
    }

    [Fact]
    public void Newer_schema_is_read_only_and_unreadable_ledger_yml_cannot_be_written()
    {
        using var newer = new TempLedger(withBase: false).Write("ledger.yml", "schema: 9\nsystem: \"x\"\n");
        var ro = Assert.Throws<LedgerReadOnlyException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(newer.Dir, Nov()), "x"));
        Assert.Equal("E_LEDGER_READONLY", ro.Code);

        using var broken = new TempLedger(withBase: false).Write("ledger.yml", "schema: [\n");
        Assert.Equal("E_LEDGER_INVALID", Assert.Throws<LedgerInvalidException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(broken.Dir, Nov()), "x")).Code);

        using var badSeq = Ledger().Write("seq.yml", "counters: [\n");
        Assert.Throws<LedgerInvalidException>(() => LedgerOps.RegisterChangeRequest(new LedgerSession(badSeq.Dir, Nov()), "x"));
    }

    [Fact]
    public void Conflict_with_an_outside_edit_rereads_and_retries()
    {
        using var l = Ledger();
        l.Seq("  C:\n    \"2611\": 0\n");
        var session = new LedgerSession(l.Dir, Nov());
        int calls = 0;
        var id = session.Run(TraceLoop.Core.Logging.LogOpType.CrNew, (snap, ctx) =>
        {
            calls++;
            var n = IdAllocator.Next(snap, 'C', "2611");
            if (calls == 1)   // 読んだ後に、他の人が C2611_001 を先に作った（git pull を模す）
                l.Write("changes/C2611_001.yml", "id: \"C2611_001\"\ntitle: \"他の人\"\nstatus: \"起票\"\n" + TempLedger.Stamp);
            var cr = new ChangeRequest { Id = IdAllocator.Format('C', "2611", n), Title = "自分", Status = CrStatus.Filed, Created = ctx.Stamp };
            var plan = new OpPlan();
            plan.Put(cr);
            plan.Put(IdAllocator.Advance(snap, 'C', "2611", n));
            return (plan, cr.Id);
        });
        Assert.Equal(2, calls);
        Assert.Equal("C2611_002", id);
        Assert.Equal("他の人", LedgerStore.Load(l.Dir).ChangeRequests["C2611_001"].Title);   // 他の人の作ったものは壊さない
    }

    [Fact]
    public void Gives_up_after_the_retry_limit()
    {
        using var l = Ledger();
        var session = new LedgerSession(l.Dir, Nov()) { MaxRetries = 1 };
        int n = 0;
        Assert.Throws<LedgerConflictException>(() => session.Run(TraceLoop.Core.Logging.LogOpType.CrNew, (snap, ctx) =>
        {
            l.Write("changes/C2611_00" + (++n) + ".yml", "id: \"C2611_00" + n + "\"\ntitle: \"t\"\nstatus: \"起票\"\n" + TempLedger.Stamp);
            var plan = new OpPlan();
            plan.Put(new ChangeRequest { Id = "C2611_00" + n, Title = "mine", Status = CrStatus.Filed, Created = ctx.Stamp });   // 毎回、同じ名前のファイルが先にできている
            return (plan, 0);
        }));
    }

    [Fact]
    public void A_seq_yml_created_by_another_process_right_after_loading_is_not_taken_for_an_unreadable_one()
    {
        // 0.81B: CI で 4 プロセスの同時登録が稀に「seq.yml を読めない」で落ちた。seq.yml の無い台帳を読んだ直後に、他のプロセスが最初の採番で作った
        using var l = Ledger();
        var snap = LedgerStore.Load(l.Dir);
        Assert.Null(snap.Seq);
        l.Seq("  C:\n    \"2611\": 1\n");
        Assert.False(LedgerSession.SeqUnusable(snap));

        using var bad = Ledger().Write("seq.yml", "counters: [\n");
        Assert.True(LedgerSession.SeqUnusable(LedgerStore.Load(bad.Dir)));
        using var notMap = Ledger().Write("seq.yml", "- 1\n");
        Assert.True(LedgerSession.SeqUnusable(LedgerStore.Load(notMap.Dir)));
    }

    [Fact]
    public async Task Four_processes_registering_at_once_get_distinct_ids()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "trace.dll");
        if (!File.Exists(Path.ChangeExtension(dll, ".runtimeconfig.json"))) return;   // CLI を別プロセスで動かせない配置（IDE など）では省略
        using var l = Ledger();
        var logDir = Path.Combine(l.Dir, "..", "logs-" + Path.GetFileName(l.Dir));
        var tasks = Enumerable.Range(0, 4).Select(p => Task.Run(async () =>
        {
            for (int i = 0; i < 5; i++)
            {
                var psi = new ProcessStartInfo("dotnet", $"\"{dll}\" cr new \"p{p}-{i}\" --ledger \"{l.Dir}\"") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
                psi.Environment["TRACELOOP_LOG_DIR"] = logDir;
                using var proc = Process.Start(psi)!;
                var err = await proc.StandardError.ReadToEndAsync();
                await proc.WaitForExitAsync();
                Assert.True(proc.ExitCode == 0, $"p{p}-{i}: exit {proc.ExitCode} {err}");
            }
        })).ToArray();
        await Task.WhenAll(tasks);
        var snap = LedgerStore.Load(l.Dir);
        Assert.Equal(20, snap.ChangeRequests.Count);                                 // 通番の取り合いで 1 件も失われない・重ならない
        // 子プロセス（本物の CLI）は固定の時計を使えず、実際の月で採番する（0.66A: 12 月に 2611 の決め打ちで落ちた）。月によらず合計で数える
        Assert.Equal(20, snap.Seq!.Counters["C"].Values.Sum());
        Assert.Empty(Errors(l.Dir));
        Assert.False(Directory.Exists(Path.Combine(l.Dir, "journal")) && Directory.EnumerateFileSystemEntries(Path.Combine(l.Dir, "journal")).Any());

        // 4 つのプロセスのログが 1 つのファイルに混ざっても、1 行 1 イベントの形が壊れない。台帳の書き込みは 20 行・op はすべて別
        var lines = Directory.EnumerateFiles(logDir, "trace-*.jsonl").SelectMany(File.ReadAllLines).ToList();
        var ops = lines.Select(x => System.Text.Json.JsonDocument.Parse(x).RootElement).Where(e => e.GetProperty("ev").GetString() == "ledger.op").ToList();
        Assert.Equal(20, ops.Count);
        Assert.Equal(20, ops.Select(e => e.GetProperty("op").GetString()).Distinct().Count());
        Assert.All(ops, e => Assert.Equal("ok", e.GetProperty("outcome").GetString()));
        try { Directory.Delete(logDir, true); } catch (IOException) { }
    }
}
