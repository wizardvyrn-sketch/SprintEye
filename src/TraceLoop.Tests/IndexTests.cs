using Microsoft.Data.Sqlite;
using TraceLoop.Cli;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

public class IndexTests
{
    sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("jst", TimeSpan.FromHours(9), "JST", "JST");
    }

    static string Copy()
    {
        var d = Path.Combine(Path.GetTempPath(), "traceloop-idx-" + Guid.NewGuid().ToString("N")[..8]);
        void Cp(string s, string t) { Directory.CreateDirectory(t); foreach (var f in Directory.GetFiles(s)) File.Copy(f, Path.Combine(t, Path.GetFileName(f)), true); foreach (var x in Directory.GetDirectories(s)) Cp(x, Path.Combine(t, Path.GetFileName(x))); }
        Cp(TestSupport.SampleLedger, d);
        return d;
    }

    static void Rm(string d) { try { Directory.Delete(d, true); } catch (IOException) { } }

    static int Expected(LedgerSnapshot s) =>
        s.Features.Count + s.TestItems.Count + s.ChangeRequests.Count + s.ChangeRequests.Values.Sum(c => c.Items.Count) + s.Discussions.Count + s.Discussions.Values.Sum(q => q.Alternatives.Count);

    [Fact]
    public void First_refresh_builds_the_index_from_the_yaml()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        Assert.False(index.Exists);
        var r = index.Refresh();
        Assert.Equal(IndexAction.Rebuild, r.Action);
        Assert.Equal(9, r.Added);
        var st = index.Stats();
        Assert.Equal(9, st.Files);
        Assert.Equal(0, st.Unreadable);
        Assert.Equal(Expected(LedgerStore.Load(d)), st.Entities);
        Assert.True(st.Links > 10);
        Assert.True(File.Exists(Path.Combine(d, "cache", "trace.db")));
        Rm(d);
    }

    [Fact]
    public void Second_refresh_changes_nothing_and_does_not_reread_unchanged_files()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var r = index.Refresh();
        Assert.Equal(IndexAction.None, r.Action);
        Assert.Equal((0, 0, 0), (r.Changed, r.Added, r.Removed));
        Rm(d);
    }

    [Fact]
    public void Edit_add_and_delete_are_detected_and_only_those_files_are_updated()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var before = index.Stats();

        File.AppendAllText(Path.Combine(d, "features", "F2611_001.yml"), "notes: \"手で追記\"\n");                                  // 変更
        File.WriteAllText(Path.Combine(d, "features", "F2611_009.yml"), "id: \"F2611_009\"\nname: \"新しい機能\"\nstatus: \"有効\"\ncreated: { by: \"u\", at: \"2026-11-05T16:00:00+09:00\" }\n");   // 追加
        File.Delete(Path.Combine(d, "tests", "T2611_002.yml"));                                                                      // 削除
        var peek = index.Peek();
        Assert.Equal((1, 1, 1), (peek.Changed, peek.Added, peek.Removed));   // 書かずに調べるだけでも分かる

        var r = index.Refresh();
        Assert.Equal(IndexAction.Refresh, r.Action);
        Assert.Equal((1, 1, 1), (r.Changed, r.Added, r.Removed));
        var after = index.Stats();
        Assert.Equal(before.Files, after.Files);                      // +1 追加 −1 削除
        Assert.Equal(before.Entities, after.Entities);
        Assert.Equal(Expected(LedgerStore.Load(d)), after.Entities);  // 索引は YAML そのものと食い違わない
        Assert.Contains("F2611_009", index.Find("新しい機能"));
        Assert.DoesNotContain("T2611_002", index.Find("言語切り替え"));
        Rm(d);
    }

    [Fact]
    public void A_newer_mtime_with_the_same_content_does_not_count_as_a_change()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var f = Path.Combine(d, "features", "F2611_001.yml");
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(1));   // git の checkout などで、中身は同じで更新時刻だけ変わる
        Assert.Equal(1, index.Peek().Changed);
        var r = index.Refresh();
        Assert.Equal(IndexAction.None, r.Action);                  // 中身が同じなので、更新も記録もしない
        Assert.Equal(0, index.Peek().Changed);                      // 控えの更新時刻は更新されている
        Rm(d);
    }

    [Fact]
    public void Backlinks_status_counts_and_search_work()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var back = index.Backlinks("F2611_001");
        Assert.Contains(("C2611_001", "start"), back);
        Assert.Contains(("C2611_001-01", "function"), back);
        Assert.Contains(("T2611_001", "feature"), back);
        Assert.Contains(("C2611_001-02", "waiting_for"), index.Backlinks("Q2611_002"));
        var counts = index.CountsByStatus();
        Assert.Equal(1, counts[('C', "対応中")]);
        Assert.Equal(1, counts[('i', "協議待ち")]);
        Assert.Contains("C2611_001", index.Find("再開カード"));          // 3 文字以上: 全文検索の索引
        Assert.Contains("C2611_001", index.Find("再開"));                 // 2 文字: LIKE
        Assert.Empty(index.Find("存在しない文字列"));
        Assert.Equal(index.Find("再開カード%"), []);                         // ワイルドカードの文字は文字として探す
        Rm(d);
    }

    [Fact]
    public void Unreadable_yaml_is_noted_without_entities_and_recovers_when_fixed()
    {
        var d = Copy();
        var f = Path.Combine(d, "features", "F2611_002.yml");
        var good = File.ReadAllText(f);
        File.WriteAllText(f, "id: [broken\n");
        var index = new LedgerIndex(d);
        var r = index.Refresh();
        Assert.Equal(1, r.Unreadable);
        Assert.Equal(1, index.Stats().Unreadable);
        Assert.Equal(Expected(LedgerStore.Load(d)), index.Stats().Entities);   // 読めないファイルの記録は索引に入らない（YAML から読めた分だけ）
        Assert.DoesNotContain("F2611_002", index.Find("F2611_002"));
        File.WriteAllText(f, good);
        File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(1));
        index.Refresh();
        Assert.Equal(0, index.Stats().Unreadable);
        Assert.Equal(Expected(LedgerStore.Load(d)), index.Stats().Entities);
        Rm(d);
    }

    [Fact]
    public void Forced_or_format_change_rebuilds_everything()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var forced = index.Refresh(force: true);
        Assert.Equal(IndexAction.Rebuild, forced.Action);
        Assert.Equal(9, forced.Added);

        using (var c = new SqliteConnection($"Data Source={index.DbPath};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand(); cmd.CommandText = "update meta set value='0' where key='format'"; cmd.ExecuteNonQuery();   // 古い形式の索引を模す
        }
        var r = index.Refresh();
        Assert.Equal(IndexAction.Rebuild, r.Action);
        Assert.Contains("形式", r.Reason);
        Assert.Equal(Expected(LedgerStore.Load(d)), index.Stats().Entities);
        Rm(d);
    }

    [Fact]
    public void Broken_database_is_set_aside_and_rebuilt()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        File.WriteAllText(index.DbPath, "これは SQLite の DB ではない");
        foreach (var e in new[] { "-wal", "-shm" }) if (File.Exists(index.DbPath + e)) File.Delete(index.DbPath + e);
        Assert.True(index.Peek().Broken);
        var r = index.Refresh();
        Assert.Equal(IndexAction.Rebuild, r.Action);
        Assert.Contains("壊れて", r.Reason);
        Assert.True(File.Exists(index.DbPath + ".broken"));                          // 消さずに退避する
        Assert.Equal(Expected(LedgerStore.Load(d)), index.Stats().Entities);
        Rm(d);
    }

    [Fact]
    public async Task Concurrent_refreshes_from_several_processes_leave_one_consistent_index()
    {
        var d = Copy();
        var errors = new List<Exception>();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() =>
        {
            try { new LedgerIndex(d).Refresh(); } catch (Exception e) { lock (errors) errors.Add(e); }
        })));
        Assert.Empty(errors);
        var st = new LedgerIndex(d).Stats();
        Assert.Equal(Expected(LedgerStore.Load(d)), st.Entities);
        Assert.Equal(9, st.Files);
        Assert.Equal(IndexAction.None, new LedgerIndex(d).Refresh().Action);
        Rm(d);
    }

    [Fact]
    public async Task Scans_and_writes_from_several_processes_at_once_keep_the_index_consistent()
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "trace.dll");
        if (!File.Exists(Path.ChangeExtension(dll, ".runtimeconfig.json"))) return;   // CLI を別プロセスで動かせない配置では省略
        var d = Copy();
        var src = Path.Combine(d, "..", "src-" + Path.GetFileName(d));
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(d, "local.yml"), $"roots:\n  app: \"{Path.GetFullPath(src).Replace("\\", "\\\\")}\"\n");
        var logDir = Path.Combine(d, "..", "logs-" + Path.GetFileName(d));
        new LedgerIndex(d).Refresh();   // 索引がある状態で始める（書き込み操作は、既にある索引だけを更新する）
        async Task Cli(params string[] args)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(dll); foreach (var a in args) psi.ArgumentList.Add(a); psi.ArgumentList.Add("--ledger"); psi.ArgumentList.Add(d);
            psi.Environment["TRACELOOP_LOG_DIR"] = logDir;
            using var proc = System.Diagnostics.Process.Start(psi)!;
            var err = await proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync();
            var internals = proc.ExitCode != 0 && Directory.Exists(logDir) ? string.Join(" | ", Directory.EnumerateFiles(logDir, "trace-*.jsonl").SelectMany(TraceLoop.Core.Logging.TraceLog.ReadLinesShared).Where(l => l.Contains("internal_error"))) : "";   // 失敗したときだけ読む（走っている他のプロセスの追記を妨げない）
            Assert.True(proc.ExitCode == 0, $"{string.Join(' ', args)}: exit {proc.ExitCode} {err} {internals}");
        }
        var work = new List<Task>();
        for (int p = 0; p < 2; p++) { var k = p; work.Add(Task.Run(async () => { for (int i = 0; i < 3; i++) await Cli("cr", "new", $"w{k}-{i}"); })); }
        for (int p = 0; p < 2; p++) work.Add(Task.Run(async () => { for (int i = 0; i < 3; i++) await Cli("scan"); }));
        await Task.WhenAll(work);

        var index = new LedgerIndex(d);
        index.Refresh();   // 最後の追いつき（書き込みの直後に別のプロセスが走査していた分）
        var snap = LedgerStore.Load(d);
        Assert.Equal(7, snap.ChangeRequests.Count);                       // 元の 1 件 + 6 件。通番は重ならない
        Assert.Equal(Expected(snap), index.Stats().Entities);             // 索引は YAML と食い違わない
        var peek = index.Peek();
        Assert.Equal(0, peek.Changed + peek.Added + peek.Removed);
        Assert.Equal(0, index.Stats().Unreadable);
        Rm(d); Rm(src); Rm(logDir);
    }

    [Fact]
    public void Wal_is_shrunk_after_a_refresh_and_auto_vacuum_is_incremental()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var wal = index.DbPath + "-wal";
        Assert.True(!File.Exists(wal) || new FileInfo(wal).Length == 0, "WAL が縮められていない");
        using var c = new SqliteConnection($"Data Source={index.DbPath};Pooling=False;Mode=ReadOnly");
        c.Open();
        using var cmd = c.CreateCommand(); cmd.CommandText = "pragma auto_vacuum";
        Assert.Equal(2L, cmd.ExecuteScalar());   // 2 = incremental
        Rm(d);
    }

    [Fact]
    public void Scan_history_keeps_only_the_latest_fifty()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        for (int i = 0; i < 60; i++) index.RecordScan("app", i, 0, 1, true, DateTimeOffset.Now);
        Assert.Equal(50, index.Count("scans"));
        Rm(d);
    }

    [Fact]
    public void Count_only_accepts_known_tables()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        Assert.Throws<ArgumentException>(() => index.Count("meta; drop table files"));
        Assert.True(index.Count("files") > 0);
        Rm(d);
    }

    // ---- 書き込みとの関係 ----

    [Fact]
    public void Writes_update_an_existing_index_but_never_create_one()
    {
        var d = Copy();
        LedgerOps.RegisterChangeRequest(new LedgerSession(d, new FixedTime(new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.FromHours(9)))), "索引なしで起票");
        Assert.False(Directory.Exists(Path.Combine(d, "cache")));   // 索引がまだ無いときは作らない（`trace scan` が作る）

        var index = new LedgerIndex(d);
        index.Refresh();
        LedgerOps.RegisterChangeRequest(new LedgerSession(d, new FixedTime(new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.FromHours(9)))), "索引ありで起票");
        Assert.Equal(0, index.Peek().Changed + index.Peek().Added + index.Peek().Removed);   // 書き込みの直後に索引が追いついている
        Assert.Contains("C2611_003", index.Find("索引ありで起票"));
        Rm(d);
    }

    [Fact]
    public void A_write_can_skip_the_index_update_and_a_later_scan_catches_up()
    {
        var d = Copy();
        var index = new LedgerIndex(d);
        index.Refresh();
        var session = new LedgerSession(d, new FixedTime(new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.FromHours(9)))) { UpdateIndex = false };
        LedgerOps.RegisterChangeRequest(session, "索引を更新しない");
        var peek = index.Peek();
        Assert.Equal((1, 1), (peek.Added, peek.Changed));   // 新しい変更要求と、変わった seq.yml
        var r = index.Refresh();
        Assert.Equal(IndexAction.Refresh, r.Action);
        Assert.Contains("C2611_002", index.Find("索引を更新しない"));
        Rm(d);
    }

    // ---- root の走査 ----

    [Theory]
    [InlineData("**/bin/**", "src/App/bin/Debug/x.dll", true)]
    [InlineData("**/bin/**", "bin/x.dll", true)]
    [InlineData("**/bin/**", "src/binary/x.cs", false)]
    [InlineData("**/obj/**", "src/App/obj/a.g.cs", true)]
    [InlineData("*.g.cs", "Foo.g.cs", true)]
    [InlineData("*.g.cs", "src/Foo.g.cs", false)]
    [InlineData("**/*.g.cs", "src/Foo.g.cs", true)]
    [InlineData("docs/**", "docs/a/b.md", true)]
    [InlineData("a?c.cs", "abc.cs", true)]
    public void Glob_patterns(string pattern, string path, bool expected) => Assert.Equal(expected, new GlobSet([pattern]).IsMatch(path));

    [Fact]
    public void Root_scan_counts_source_files_by_language_and_skips_excluded_and_vcs_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "traceloop-root-" + Guid.NewGuid().ToString("N")[..8]);
        void W(string rel, string text = "x") { var p = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        W("src/A.cs", "class A{}"); W("src/B.cs"); W("src/Main.xaml"); W("src/notes.md"); W("src/bin/Debug/C.cs"); W("src/obj/D.cs"); W(".git/E.cs"); W("src/gen/F.g.cs"); W("tool.py");
        var cfg = new RootConfig("app", Vcs.Git, [Lang.CSharp, Lang.Python], ["**/bin/**", "**/obj/**", "**/*.g.cs"], null);
        var r = RootScanner.Scan(cfg, root);
        Assert.True(r.Reachable);
        Assert.Equal(4, r.Files);                                   // A.cs・B.cs・Main.xaml・tool.py
        Assert.Equal(3, r.ByLanguage["csharp"]);
        Assert.Equal(1, r.ByLanguage["python"]);
        Assert.False(RootScanner.Scan(cfg, Path.Combine(root, "none")).Reachable);
        Assert.False(RootScanner.Scan(cfg, null).Reachable);
        Rm(root);
    }

    // ---- CLI: trace scan ----

    static async Task<(int Code, string Out, string Err)> Run(string cwd, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await TraceApp.RunAsync(args, o, e, k => k == "TRACELOOP_LOG" ? "off" : null, cwd);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task Scan_builds_the_index_then_reports_no_change_and_flags_an_unreachable_root()
    {
        var d = Copy();
        var first = await Run(d, "scan", "--ledger", d);
        Assert.Equal(TraceApp.CheckFailed, first.Code);                 // サンプルの root はパス未設定
        Assert.Contains("索引: 作り直し（初めての作成）", first.Out);
        Assert.Contains("YAML 9 ファイル", first.Out);
        Assert.Contains("E_ROOT_UNREACHABLE", first.Err);
        var second = await Run(d, "scan", "--ledger", d);
        Assert.Contains("索引: 変化なし", second.Out);
        var rebuilt = await Run(d, "scan", "--ledger", d, "--rebuild");
        Assert.Contains("指定により作り直し", rebuilt.Out);
        Rm(d);
    }

    [Fact]
    public async Task Scan_with_a_reachable_root_succeeds_and_lists_file_counts()
    {
        var d = Copy();
        var src = Path.Combine(d, "..", "src-" + Path.GetFileName(d));
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "A.cs"), "class A {}");
        File.WriteAllText(Path.Combine(d, "local.yml"), $"roots:\n  app: \"{Path.GetFullPath(src).Replace("\\", "\\\\")}\"\n");
        var r = await Run(d, "scan", "--ledger", d);
        Assert.Equal(TraceApp.Ok, r.Code);
        Assert.Contains("root app: 到達できる・csharp 1 ファイル", r.Out);
        Assert.Equal(1, new LedgerIndex(d).Count("scans"));
        Rm(d); Rm(src);
    }
}
