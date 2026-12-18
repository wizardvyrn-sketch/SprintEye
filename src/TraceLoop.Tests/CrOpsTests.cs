using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

/// <summary>変更要求を閉じる・持ち越し・中止・確認済み・バックログ・保守資料（spec 04 §4.8）。</summary>
public class CrOpsTests
{
    const string Yymm = TestClock.Yymm;
    static string Mini => Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1");

    /// <summary>サンプルの取り込みファイルを入れた台帳（C_001 = アイテム 3・未決の協議 1、C_002 = 実装済み 1・対象外 1）。</summary>
    static (string Dir, LedgerSession S) Imported()
    {
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-cr-" + Guid.NewGuid().ToString("N")[..8]);
        LedgerInit.Create(dir, "MiniApp", [new InitRoot("mini", Mini, Vcs.None)], "tester");
        var s = new LedgerSession(dir, userName: () => "tester");
        var d = new List<Diag>();
        var pkg = ImportPackageReader.Read(YamlCodec.Parse(File.ReadAllText(Path.Combine(TestSupport.RepoRoot(), "samples", "import", "example-import.yml"))), "e.yml", d)!;
        ImportOps.Apply(s, pkg, "example-import.yml");
        return (dir, s);
    }

    static void AssertValid(string dir) => Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(dir)), d => d.Severity == Severity.Error);

    [Fact]
    public void Verify_marks_an_implemented_item_confirmed_with_who_when_how_and_only_from_implemented_or_tested()
    {
        var (dir, s) = Imported();
        var it = $"C{Yymm}_002-01";   // 実装済み
        Assert.Throws<LedgerRequestException>(() => CrOps.Verify(s, $"C{Yymm}_001-01", VerifyMethod.Review, null));   // 未着手
        Assert.Throws<LedgerRequestException>(() => CrOps.Verify(s, $"C{Yymm}_002-02", VerifyMethod.Review, null));   // 対象外
        var v = CrOps.Verify(s, it, VerifyMethod.Review, "レビュー済み");
        Assert.Equal((ItemStatus.Verified, "tester", VerifyMethod.Review), (v.Status, v.Verified!.By, v.Verified.Method));
        Assert.Equal("確認済み", v.History.Last().To);
        Assert.Throws<LedgerRequestException>(() => CrOps.Verify(s, it, VerifyMethod.Device, null));                    // すでに確認済み
        // 状態を戻すと、確認の記録は消える（確認済みでないアイテムに verified が残ると検査に違反する）
        var back = ItemOps.SetStatus(s, it, ItemStatus.Implemented);
        Assert.Null(back.Verified);
        AssertValid(dir);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Close_completes_only_when_all_items_are_confirmed_or_out_of_scope_and_nothing_is_written_otherwise()
    {
        var (dir, s) = Imported();
        var c2 = $"C{Yymm}_002";
        var before = LedgerStore.Load(dir).FileHash.OrderBy(x => x.Key).ToList();
        var ex = Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c2, false, null, null));       // 実装済みのアイテムが残っている
        Assert.Contains("完了判定を満たしていません", ex.Message);
        Assert.Contains($"{c2}-01", ex.Message);
        Assert.Equal(before, LedgerStore.Load(dir).FileHash.OrderBy(x => x.Key).ToList());
        CrOps.Verify(s, $"{c2}-01", VerifyMethod.Device, null);
        var done = CrOps.Close(s, c2, false, null, null);
        Assert.Equal((CrStatus.Done, null, "tester"), (done.Status, done.Closed!.Forced, done.Closed.By));
        AssertValid(dir);
        Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c2, false, null, null));                  // すでに完了
        Assert.Throws<LedgerRequestException>(() => ItemOps.SetStatus(s, $"{c2}-01", ItemStatus.Implemented)); // 閉じたら触れない
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Open_questions_block_completion_including_deferred_ones()
    {
        var (dir, s) = Imported();
        var snap = LedgerStore.Load(dir);
        var c1 = snap.ChangeRequests[$"C{Yymm}_001"];
        var all = c1 with { Items = [.. c1.Items.Select(i => i with { Status = ItemStatus.OutOfScope, Reason = "x" })] };
        var q = snap.Discussions[c1.Questions[0]];
        Assert.Equal(["協議 " + q.Id + "（未回答）"], CrOps.Evaluate(snap, all).Blockers);
        snap.Discussions[q.Id] = q with { Status = QStatus.Deferred, Deferred = new Deferred(null, "あとで") };
        Assert.False(CrOps.Evaluate(snap, all).Complete);                     // 保留も未決として数える
        snap.Discussions[q.Id] = q with { Status = QStatus.Withdrawn, WithdrawnReason = "不要" };
        Assert.True(CrOps.Evaluate(snap, all).Complete);                      // 取り下げは決定扱い
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Force_close_needs_a_reason_records_forced_and_is_valid()
    {
        var (dir, s) = Imported();
        var c1 = $"C{Yymm}_001";
        Assert.Contains("理由", Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c1, true, null, null)).Message);
        Assert.Contains("同時に使えません", Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c1, true, "x", "バックログ")).Message);
        var done = CrOps.Close(s, c1, true, "お客様の判断で打ち切り", null);
        Assert.Equal((CrStatus.Done, true, "お客様の判断で打ち切り"), (done.Status, done.Closed!.Forced, done.Closed.Reason));
        Assert.StartsWith("強制して閉じた", done.History.Last().Reason);
        AssertValid(dir);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Carry_over_to_a_new_backlog_change_moves_unfinished_items_and_open_questions_and_closes_without_force()
    {
        var (dir, s) = Imported();
        var c1 = $"C{Yymm}_001";
        var closed = CrOps.Close(s, c1, false, null, "バックログ（次の開発）");
        var snap = LedgerStore.Load(dir);
        var target = snap.ChangeRequests.Values.Single(c => c.Title == "バックログ（次の開発）");
        Assert.Equal((CrStatus.Filed, c1), (target.Status, target.Background!.Split(' ')[0]));
        Assert.Equal(3, target.Items.Count);
        Assert.All(target.Items, i => Assert.Contains($"持ち越し（元 {c1}-", i.History.Single().Reason));
        Assert.Equal(ItemKind.Impact, target.Items[1].Kind);                                               // 種類・影響個所・機能はそのまま写る
        Assert.Equal("src/MiniApp.Core/MemoService.cs", target.Items[0].Anchor!.File);
        Assert.Equal(snap.ChangeRequests[c1].Items.Select(i => i.Function), target.Items.Select(i => i.Function));
        Assert.Equal(snap.ChangeRequests[c1].Questions, target.Questions);                                  // 未決の協議も移る
        Assert.Equal((CrStatus.Done, null), (closed.Status, closed.Closed!.Forced));
        Assert.Contains("持ち越し", closed.Closed.Reason);
        Assert.All(snap.ChangeRequests[c1].Items, i => { Assert.Equal(ItemStatus.OutOfScope, i.Status); Assert.StartsWith("持ち越し → ", i.Reason); });
        AssertValid(dir);
        var sweep = LedgerSweep.Run(snap, DateOnly.FromDateTime(TestClock.Now.DateTime));
        Assert.DoesNotContain(sweep, f => f.Code == "S_CR_CLOSED_OPEN_Q");                         // 移した先があるので「終わった変更要求に未決が残る」にはならない
        // バックログに出る
        var groups = BacklogView.Compute(snap);
        Assert.Contains(groups, g => g.Id == target.Id && g.Items.Count == 3 && g.Questions.Count == 1);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Carry_over_to_an_existing_open_change_appends_numbered_items_and_rejects_bad_targets()
    {
        var (dir, s) = Imported();
        var (c1, c2) = ($"C{Yymm}_001", $"C{Yymm}_002");
        Assert.Contains("自身", Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c1, false, null, c1)).Message);
        Assert.Throws<LedgerRequestException>(() => CrOps.Close(s, c1, false, null, $"C{Yymm}_099"));         // 台帳にない
        CrOps.Close(s, c1, false, null, c2);
        var snap = LedgerStore.Load(dir);
        Assert.Equal([$"{c2}-01", $"{c2}-02", $"{c2}-03", $"{c2}-04", $"{c2}-05"], snap.ChangeRequests[c2].Items.Select(i => i.Id).ToArray());
        Assert.Contains(snap.ChangeRequests[c1].Questions[0], snap.ChangeRequests[c2].Questions);
        // 持ち越すものがなければ断る
        var (dir2, s2) = Imported();
        var only = $"C{Yymm}_002";
        CrOps.Verify(s2, $"{only}-01", VerifyMethod.Review, null);
        Assert.Contains("持ち越すものがありません", Assert.Throws<LedgerRequestException>(() => CrOps.Close(s2, only, false, null, "x")).Message);
        AssertValid(dir);
        TmpCopy.Rm(dir); TmpCopy.Rm(dir2);
    }

    [Fact]
    public void Carry_over_keeps_waiting_items_waiting_only_while_the_question_is_open()
    {
        var (dir, s) = Imported();
        var c1 = $"C{Yymm}_001";
        var q = LedgerStore.Load(dir).ChangeRequests[c1].Questions[0];
        QaOps.Wait(s, $"{c1}-01", q);
        CrOps.Close(s, c1, false, null, "バックログ");
        var snap = LedgerStore.Load(dir);
        var moved = snap.ChangeRequests.Values.Single(c => c.Title == "バックログ").Items;
        Assert.Equal((ItemStatus.Waiting, q), (moved[0].Status, Assert.Single(moved[0].WaitingFor)));
        Assert.Equal(ItemStatus.NotStarted, moved[1].Status);
        AssertValid(dir);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Cancel_needs_a_reason_and_records_it_and_leaves_items_alone()
    {
        var (dir, s) = Imported();
        var c1 = $"C{Yymm}_001";
        Assert.Throws<LedgerRequestException>(() => CrOps.Cancel(s, c1, " "));
        var c = CrOps.Cancel(s, c1, "要件が無くなった");
        Assert.Equal((CrStatus.Cancelled, "要件が無くなった"), (c.Status, c.Closed!.Reason));
        Assert.Equal(3, LedgerStore.Load(dir).ChangeRequests[c1].Items.Count);
        AssertValid(dir);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Report_contains_features_changes_decisions_backlog_marks_drafts_and_escapes_markup()
    {
        var (dir, s) = Imported();
        var snap0 = LedgerStore.Load(dir);
        // 人が確認・直した記録は「下書き」でなくなる
        FeatureOps.Rename(s, $"F{Yymm}_001", "メモの登録・検索 <確認済み>");
        CrOps.Verify(s, $"C{Yymm}_002-01", VerifyMethod.Review, null);
        CrOps.Close(s, $"C{Yymm}_001", false, null, "バックログ");
        var snap = LedgerStore.Load(dir);
        var doc = MaintenanceReport.Build(snap, new DateTimeOffset(2026, 11, 10, 9, 30, 0, TimeSpan.FromHours(9)), "0.63A", new Dictionary<string, string?> { ["mini"] = "abc123def456" });
        var md = doc.ToMarkdown();
        var html = doc.ToHtml();
        Assert.Contains("# MiniApp 保守資料（台帳の写し）", md);
        Assert.Contains("出力時点の版: abc123def456", md);
        Assert.Contains("## 2. 機能一覧", md);
        Assert.Contains("メモの集計表示", md);
        Assert.Contains("src/MiniApp.Report/MemoReport.cs", md);
        Assert.Contains("MemoService.Archive", md);                     // 影響個所の記号名（locator）
        Assert.Contains("持ち越し", md);                                  // 閉じた記録・持ち越し
        Assert.Contains("## 5. 未了・バックログ", md);
        Assert.Contains("バックログ", md);
        Assert.Contains("下書き", md);                                   // 取り込みのままのものに印
        var featureRows = md.Split('\n').Where(l => l.StartsWith($"| F{Yymm}_00")).ToList();
        Assert.Contains(featureRows, r => r.Contains("<確認済み>") && !r.Contains("下書き"));   // 人が直した機能は下書きでない
        Assert.Contains(featureRows, r => r.Contains("メモの集計表示") && r.Contains("下書き"));
        Assert.Contains("&lt;確認済み&gt;", html);                         // HTML は escape
        Assert.DoesNotContain("<確認済み>", html);
        Assert.Contains("<table>", html);
        Assert.Contains("charset=\"utf-8\"", html);
        Assert.DoesNotContain(Mini, md);                                // この PC のソースの場所は書かない
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Git_rev_is_read_from_the_git_folder_without_running_git()
    {
        var d = Path.Combine(Path.GetTempPath(), "traceloop-git-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(d, ".git", "refs", "heads"));
        File.WriteAllText(Path.Combine(d, ".git", "HEAD"), "ref: refs/heads/main\n");
        File.WriteAllText(Path.Combine(d, ".git", "refs", "heads", "main"), "0123456789abcdef0123456789abcdef01234567\n");
        Assert.Equal("0123456789ab", MaintenanceReport.ReadGitRev(d));
        File.Delete(Path.Combine(d, ".git", "refs", "heads", "main"));
        File.WriteAllText(Path.Combine(d, ".git", "packed-refs"), "# pack-refs\nfedcba9876543210fedcba9876543210fedcba98 refs/heads/main\n");
        Assert.Equal("fedcba987654", MaintenanceReport.ReadGitRev(d));
        File.WriteAllText(Path.Combine(d, ".git", "HEAD"), "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n");   // detached
        Assert.Equal("aaaaaaaaaaaa", MaintenanceReport.ReadGitRev(d));
        Assert.Null(MaintenanceReport.ReadGitRev(Path.Combine(d, "nope")));
        Directory.Delete(d, true);
    }
}
