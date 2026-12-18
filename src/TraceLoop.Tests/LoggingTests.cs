using System.IO.Compression;
using System.Text.Json;
using TraceLoop.Cli;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

public class LoggingTests
{
    sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("jst", TimeSpan.FromHours(9), "JST", "JST");
    }

    static string TempDir() => Path.Combine(Path.GetTempPath(), "traceloop-log-" + Guid.NewGuid().ToString("N")[..8]);
    static FixedTime Nov7 => new(new DateTimeOffset(2026, 11, 7, 10, 30, 15, 123, TimeSpan.FromHours(9)));
    static List<JsonElement> Lines(string dir) => [.. Directory.EnumerateFiles(dir, "trace-*.jsonl").Order().SelectMany(File.ReadAllLines).Select(l => JsonDocument.Parse(l).RootElement.Clone())];

    // ---- 型で書けないものを決める（spec 08 §8.1.3）----

    [Theory]
    [InlineData("F2611_001")]
    [InlineData("C2611_004-01")]
    [InlineData("Q2611_031-B")]
    public void Ids_in_the_id_form_are_accepted(string id) => Assert.Equal(id, LogId.From(id).Value);

    [Theory]
    [InlineData("再開カードの題名")]
    [InlineData("hello world")]
    [InlineData("F2611_001 秘密")]
    public void Free_text_cannot_become_an_id(string text) => Assert.Throws<ArgumentException>(() => LogId.From(text));

    [Fact]
    public void Other_types_reject_free_text_too()
    {
        Assert.Throws<ArgumentException>(() => LogCode.From("E_MADE_UP"));
        Assert.Throws<ArgumentException>(() => LogCode.From("お客様の本文"));
        Assert.Throws<ArgumentException>(() => LogRef.From("secret text"));
        Assert.Throws<ArgumentException>(() => LogRule.From("W_UNKNOWN"));
        Assert.Equal("op:3f9a1c20", LogRef.Op("3f9a1c20").Value);
        Assert.Equal("E_CONFLICT", LogCode.From("E_CONFLICT").Value);
    }

    [Fact]
    public void File_name_type_drops_the_folder_part()
    {
        Assert.Equal("ledger.yml", LogFileName.Of(@"C:\Users\customer\secret-project\ledger.yml").Value);
        Assert.Equal("FC_QA_sample.xlsx", LogFileName.Of("/home/x/proj/FC_QA_sample.xlsx").Value);
        Assert.Throws<ArgumentException>(() => LogFileName.Of(""));
    }

    [Fact]
    public void Exception_type_name_does_not_carry_the_message()
    {
        var n = LogTypeName.Of(new InvalidOperationException("SECRET-MESSAGE"));
        Assert.Equal("InvalidOperationException", n.Value);
        Assert.DoesNotContain("SECRET", n.Value);
    }

    [Fact]
    public void Hash_is_twelve_hex_digits_and_never_the_content()
    {
        var h = LogHash.Of("顧客の本文"u8.ToArray());
        Assert.Matches("^[0-9a-f]{12}$", h.Value);
    }

    // ---- JSONL の形 ----

    [Fact]
    public void Events_are_written_as_one_json_line_with_the_common_fields()
    {
        var dir = TempDir();
        var log = new TraceLog(dir, Nov7, LogSource.Cli, "a1b2c3d4");
        var req = log.BeginRequest();
        log.Write(new LedgerOpEvent(LogOpType.CrNew, [LogId.From("C2611_002")], 2, LogOutcome.Ok, 12) { Op = "3f9a1c20" });
        var e = Assert.Single(Lines(dir));
        Assert.Equal("2026-11-07T10:30:15.123+09:00", e.GetProperty("t").GetString());
        Assert.Equal("ledger.op", e.GetProperty("ev").GetString());
        Assert.Equal("info", e.GetProperty("lvl").GetString());
        Assert.Equal("cli", e.GetProperty("src").GetString());
        Assert.Equal("a1b2c3d4", e.GetProperty("run").GetString());
        Assert.Equal(req, e.GetProperty("req").GetString());
        Assert.Equal("cli-a1b2c3d4-1", req);
        Assert.Equal("3f9a1c20", e.GetProperty("op").GetString());
        Assert.Equal("cr_new", e.GetProperty("type").GetString());
        Assert.Equal("C2611_002", e.GetProperty("ids")[0].GetString());
        Assert.Equal(1, e.GetProperty("ids_n").GetInt32());
        Assert.Equal(2, e.GetProperty("files").GetInt32());
        Assert.Equal("ok", e.GetProperty("outcome").GetString());
        Assert.Equal("trace-20261107.jsonl", Path.GetFileName(Directory.GetFiles(dir, "trace-*.jsonl").Single()));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Many_ids_are_written_as_a_count_only()
    {
        var dir = TempDir();
        var log = new TraceLog(dir, Nov7, LogSource.Cli);
        log.Write(new LedgerOpEvent(LogOpType.CrNew, [.. Enumerable.Range(1, 30).Select(i => LogId.From($"F2611_{i:D3}"))], 30, LogOutcome.Ok, 1));
        var e = Assert.Single(Lines(dir));
        Assert.Equal(30, e.GetProperty("ids_n").GetInt32());
        Assert.False(e.TryGetProperty("ids", out _));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Every_implemented_event_is_in_the_closed_catalog()
    {
        LogEvent[] sample =
        [
            new StartEvent("0.43A", "1.0", 1, LogOs.Windows, new ExternalState(false, false, false)), new ShutdownEvent(5, 0),
            new InternalErrorEvent("0123abcd", LogTypeName.Of(new Exception()), LogRequestType.Check),
            new LedgerOpEvent(LogOpType.CrNew, [], 1, LogOutcome.Ok, 1), new LedgerLockEvent(10, LogLockOutcome.Busy),
            new LedgerRecoverEvent(LogRecoverAction.Discard, "0123abcd", 1), new LedgerBackupEvent(1, 1), new LedgerConflictEvent([], 1),
            new CheckRunEvent(new Dictionary<string, long> { ["E_REF"] = 1 }, 1), new DiagEvent(new Dictionary<string, bool> { ["ledger"] = true }),
        ];
        Assert.All(sample, e => Assert.Contains(e.Ev, LogEvent.Catalog));
        var dir = TempDir();
        var log = new TraceLog(dir, Nov7, LogSource.Cli);
        foreach (var e in sample) log.Write(e);
        Assert.Equal(sample.Length, Lines(dir).Count);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Rule_counts_only_accept_known_rules()
    {
        var dir = TempDir();
        var log = new TraceLog(dir, Nov7, LogSource.Cli);
        Assert.Throws<ArgumentException>(() => log.Write(new CheckRunEvent(new Dictionary<string, long> { ["お客様のファイル名.yml"] = 1 }, 1)));
        Assert.False(Directory.Exists(dir) && Directory.EnumerateFiles(dir, "trace-*.jsonl").Any(f => File.ReadAllText(f).Contains("お客様")));
    }

    [Fact]
    public void Disabled_log_writes_nothing()
    {
        TraceLog.Off.Write(new ShutdownEvent(1, 0));
        Assert.False(TraceLog.Off.Enabled);
    }

    [Fact]
    public async Task Concurrent_writers_never_corrupt_a_line()
    {
        var dir = TempDir();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(p => Task.Run(() =>
        {
            var log = new TraceLog(dir, Nov7, LogSource.Cli, $"0000000{p}");
            for (int i = 0; i < 150; i++) log.Write(new LedgerOpEvent(LogOpType.CrNew, [LogId.From($"C2611_{i + 1:D3}")], 1, LogOutcome.Ok, i));
        })));
        Assert.Equal(600, Lines(dir).Count);   // 全行が壊れずに読める
        Directory.Delete(dir, true);
    }

    // ---- 保持期間（14 日・50 MB）----

    [Fact]
    public void Cleanup_removes_logs_older_than_14_days()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        foreach (var d in new[] { "20261001", "20261022", "20261024", "20261106", "20261107" }) File.WriteAllText(Path.Combine(dir, $"trace-{d}.jsonl"), "{}\n");
        var removed = new TraceLog(dir, Nov7, LogSource.Cli).Cleanup();   // 今日 11-07 から 14 日前は 10-24。それより古い（10-01・10-22）を消す
        Assert.Equal(2, removed);
        Assert.Equal(["trace-20261024.jsonl", "trace-20261106.jsonl", "trace-20261107.jsonl"], Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).Order().ToArray());
        Directory.Delete(dir, true);
    }

    [Fact]
    public void Cleanup_keeps_the_total_under_50_MB_oldest_first_and_keeps_today()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        foreach (var d in new[] { "20261104", "20261105", "20261106", "20261107" })
            using (var fs = new FileStream(Path.Combine(dir, $"trace-{d}.jsonl"), FileMode.Create)) fs.SetLength(20 * 1024 * 1024);   // 4 × 20 MB = 80 MB
        new TraceLog(dir, Nov7, LogSource.Cli).Cleanup();
        var left = Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["trace-20261106.jsonl", "trace-20261107.jsonl"], left);   // 古い順に消して 40 MB（50 MB 以下）。今日の分は残る
        Directory.Delete(dir, true);
    }

    // ---- CLI の経路 ----

    static string FixtureLedger(string root)
    {
        var d = Path.Combine(root, "ledger");
        void Copy(string s, string t) { Directory.CreateDirectory(t); foreach (var f in Directory.GetFiles(s)) File.Copy(f, Path.Combine(t, Path.GetFileName(f)), true); foreach (var x in Directory.GetDirectories(s)) Copy(x, Path.Combine(t, Path.GetFileName(x))); }
        Copy(TestSupport.SampleLedger, d);
        return d;
    }

    [Fact]
    public async Task Cli_run_writes_start_check_run_and_shutdown_with_one_request_id()
    {
        var root = TempDir(); var logs = Path.Combine(root, "logs"); var ledger = FixtureLedger(root);
        var code = await TraceApp.RunAsync(["check", "--ledger", ledger], new StringWriter(), new StringWriter(), k => k == "TRACELOOP_LOG_DIR" ? logs : null, root);
        Assert.Equal(0, code);
        var ev = Lines(logs);
        Assert.Equal(["start", "check.run", "shutdown"], ev.Select(e => e.GetProperty("ev").GetString()!).ToArray());
        Assert.Single(ev.Select(e => e.GetProperty("req").GetString()).Distinct());
        Assert.Single(ev.Select(e => e.GetProperty("run").GetString()).Distinct());
        var run = ev[1].GetProperty("violations");
        Assert.Equal(1, run.GetProperty("I_NO_TEST").GetInt32());
        Assert.False(ev[0].GetProperty("external_ai").GetBoolean());   // 外部送信の状態は常に OFF として残る
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Unexpected_exception_logs_only_the_type_and_a_ref_and_shows_the_user_only_the_ref()
    {
        var root = TempDir(); var logs = Path.Combine(root, "logs"); var ledger = FixtureLedger(root);
        var err = new StringWriter();
        // 書き込みの途中で、内容を含む例外が出た場合（ここでは停止点の注入の口から投げる）
        var code = await TraceApp.RunAsync(["cr", "new", "秘密の題名", "--ledger", ledger], new StringWriter(), err, k => k == "TRACELOOP_LOG_DIR" ? logs : null, root,
            stepHook: s => { if (s == "verified") throw new InvalidOperationException("SECRET-CONTENT-IN-MESSAGE"); });
        Assert.Equal(TraceApp.Internal, code);
        var e = err.ToString();
        Assert.Contains("E_INTERNAL", e);
        Assert.Matches(@"ref: [0-9a-f]{8}", e);
        Assert.DoesNotContain("SECRET", e);
        Assert.DoesNotContain("秘密", e);
        var ev = Lines(logs).Single(x => x.GetProperty("ev").GetString() == "internal_error");
        Assert.Equal("error", ev.GetProperty("lvl").GetString());
        Assert.Equal("InvalidOperationException", ev.GetProperty("exception").GetString());
        Assert.Equal("cr_new", ev.GetProperty("type").GetString());
        Assert.Contains(ev.GetProperty("ref").GetString()!, e);
        Assert.DoesNotContain("SECRET", File.ReadAllText(Directory.GetFiles(logs, "trace-*.jsonl").Single()));
        Assert.DoesNotContain("秘密", File.ReadAllText(Directory.GetFiles(logs, "trace-*.jsonl").Single()));
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Ledger_op_in_the_log_matches_the_op_in_the_history_and_the_journal_name()
    {
        var root = TempDir(); var logs = Path.Combine(root, "logs"); var ledger = FixtureLedger(root);
        var names = new List<string>();
        var code = await TraceApp.RunAsync(["cr", "new", "題名", "--ledger", ledger], new StringWriter(), new StringWriter(), k => k == "TRACELOOP_LOG_DIR" ? logs : null, root,
            clock: FixtureClock.Nov2026, stepHook: s => { if (s == "committed") names.AddRange(Directory.GetDirectories(Path.Combine(ledger, "journal")).Select(Path.GetFileName)!); });
        Assert.Equal(0, code);
        var op = Lines(logs).Single(x => x.GetProperty("ev").GetString() == "ledger.op").GetProperty("op").GetString();
        Assert.Equal(op, Assert.Single(names));   // ジャーナルの名前 = ログの op
        var history = LedgerStore.Load(ledger).ChangeRequests["C2611_002"].History.Single();
        Assert.Equal($"op:{op}", history.Ref);    // 台帳の履歴の ref から、ログの 1 行に辿れる
        Directory.Delete(root, true);
    }

    // ---- diag ----

    [Fact]
    public async Task Diag_reports_state_without_content_and_fails_when_a_root_is_unreachable()
    {
        var root = TempDir(); var ledger = FixtureLedger(root);
        var o = new StringWriter();
        var code = await TraceApp.RunAsync(["diag", "--ledger", ledger], o, new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root);
        var text = o.ToString();
        Assert.Equal(TraceApp.CheckFailed, code);   // サンプルの root はパス未設定
        Assert.Contains("NG  root の到達性: app=パス未設定", text);
        Assert.Contains("OK  ロック: 空いている", text);
        Assert.Contains("OK  外部への送信: すべて OFF", text);
        Assert.Contains("--  SQLite の索引: まだない", text);
        Assert.DoesNotContain("再開カード", text);   // 変更要求の題名などの中身は出さない
        Directory.Delete(root, true);

        var root2 = TempDir(); var ledger2 = FixtureLedger(root2);
        File.WriteAllText(Path.Combine(ledger2, "local.yml"), $"roots:\n  app: \"{root2.Replace("\\", "\\\\")}\"\n");
        var o2 = new StringWriter();
        Assert.Equal(TraceApp.Ok, await TraceApp.RunAsync(["diag", "--ledger", ledger2], o2, new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root2));
        Assert.Contains("OK  root の到達性: app=到達できる", o2.ToString());
        Directory.Delete(root2, true);
    }

    [Fact]
    public async Task Diag_and_check_do_not_create_files_in_a_clean_ledger()
    {
        var root = TempDir(); var ledger = FixtureLedger(root);
        List<string> Listing() => [.. Directory.EnumerateFileSystemEntries(ledger, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(ledger, f)).Order()];
        var before = Listing();
        await TraceApp.RunAsync(["diag", "--ledger", ledger], new StringWriter(), new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root);
        await TraceApp.RunAsync(["check", "--ledger", ledger], new StringWriter(), new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root);
        await TraceApp.RunAsync(["config", "--ledger", ledger], new StringWriter(), new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root);
        Assert.Equal(before, Listing());   // 読むだけのコマンドは、台帳のフォルダに何も作らない（.lock も）
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Diag_shows_a_held_lock_and_leftover_journals()
    {
        var root = TempDir(); var ledger = FixtureLedger(root);
        Directory.CreateDirectory(Path.Combine(ledger, "journal", "0123abcd"));
        using var held = new FileStream(Path.Combine(ledger, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        File.WriteAllText(Path.Combine(ledger, ".lock.info"), "{\"user\":\"alice\",\"machine\":\"PC1\",\"pid\":7,\"at\":\"2026-11-07T10:00:00\"}");
        var o = new StringWriter();
        await TraceApp.RunAsync(["diag", "--ledger", ledger], o, new StringWriter(), k => k == "TRACELOOP_LOG" ? "off" : null, root);
        Assert.Contains("NG  ロック: 使用中: 利用者 alice", o.ToString());
        Assert.Contains("NG  書き込みの残り: 1 件", o.ToString());
        held.Dispose();
        Directory.Delete(root, true);
    }

    [Fact]
    public async Task Diag_bundle_contains_the_diagnosis_and_recent_log_but_no_local_paths()
    {
        var root = TempDir(); var logs = Path.Combine(root, "logs"); var ledger = FixtureLedger(root);
        var env = (string k) => k == "TRACELOOP_LOG_DIR" ? logs : null;
        await TraceApp.RunAsync(["check", "--ledger", ledger], new StringWriter(), new StringWriter(), env, root);   // ログを作っておく
        var zipPath = Path.Combine(root, "bundle.zip");
        var o = new StringWriter();
        Assert.True(await TraceApp.RunAsync(["diag", "--ledger", ledger, "--bundle", zipPath], o, new StringWriter(), env, root) is 0 or 1);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(["diag.txt", "log-recent.jsonl"], zip.Entries.Select(e => e.FullName).Order().ToArray());
            string Read(string n) { using var r = new StreamReader(zip.GetEntry(n)!.Open()); return r.ReadToEnd(); }
            Assert.Contains("診断", Read("diag.txt"));
            Assert.Contains("\"ev\":\"check.run\"", Read("log-recent.jsonl"));
            Assert.DoesNotContain(root, Read("diag.txt"));       // 利用者名などを含みうるフォルダのパスを出さない
            Assert.DoesNotContain(ledger, Read("log-recent.jsonl"));
        }
        Assert.Contains("問い合わせ用の zip", o.ToString());
        Directory.Delete(root, true);
    }
}
