using System.Text;
using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>Q&amp;A 表の取り込み（spec 04 §4.4）。架空の表 samples/qa で、表の読み方・案の書き方・状態・再取り込み・決定・紐づけを確かめる。</summary>
public class QaImportTests
{
    static string Qa(string name) => Path.Combine(TestSupport.RepoRoot(), "samples", "qa", name);
    static QaProfile SampleProfile() => QaProfile.Parse("fc", File.ReadAllText(Qa("fc-qa.profile.yml")));
    static LedgerSession Session(string d) => new(d, FixtureClock.Nov2026, userName: () => "tester");

    const string CsvProfile = """
        format: 1
        sheets:
          - name: "x"
            header_row: 1
            columns: { no: "No", asked_at: "日付", asked_by: "質問者", question: "質問", answered_by: "回答者", answer: "回答", status: "状態", refs: "関連ID" }
            alternatives: { style: "branch-rows" }
        """;

    [Fact]
    public void Excel_cells_are_normalised_numbers_to_strings_dates_to_iso_and_merged_cells_expanded()
    {
        var t = QaTableReader.Read(Qa("FC_QA_sample.xlsx")).First(x => x.Name == "Q&A");
        Assert.Equal("1", t.Cell(4, 0));                              // 数値セルの No は整数の文字列
        Assert.Equal("1-A", t.Cell(5, 0));                            // 文字列の No と混在
        Assert.Equal("2026-11-05", t.Cell(4, 1));                     // 日付は YYYY-MM-DD
        Assert.Equal("決定", t.Cell(5, 6));                           // 結合セル（G4:G6）は範囲の全体に展開
        Assert.Equal("F2611_001", t.Cell(6, 7));
        Assert.Equal(3, QaTableReader.Read(Qa("FC_QA_sample.xlsx")).Count);
    }

    [Fact]
    public void Csv_encoding_is_detected_shift_jis_when_not_utf8_and_utf8_with_or_without_bom()
    {
        var sjis = QaTableReader.Read(Qa("FC_QA_sample_sjis.csv"));
        Assert.Equal("中断理由をどこに見せるか", sjis[0].Cell(2, 3));
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-csv-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var bom = Path.Combine(dir, "bom.csv"); var plain = Path.Combine(dir, "plain.csv");
        File.WriteAllBytes(bom, [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("No,質問\n1,日本語の質問\n")]);
        File.WriteAllBytes(plain, Encoding.UTF8.GetBytes("No,質問\n1,日本語の質問\n"));
        Assert.Equal("日本語の質問", QaTableReader.Read(bom)[0].Cell(2, 1));
        Assert.Equal("日本語の質問", QaTableReader.Read(plain)[0].Cell(2, 1));
        Assert.Throws<QaImportException>(() => QaTableReader.Read(plain, "ebcdic"));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void The_sample_workbook_imports_with_the_expected_counts_alternatives_and_warnings()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var r = QaOps.Import(Session(d), SampleProfile(), QaTableReader.Read(Qa("FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        Assert.Equal((51, 2, 0), (r.Created.Count, r.Updated.Count, r.Skipped));            // 53 件（9+1+41+2）。サンプル台帳にある 2 件は更新
        Assert.Equal(92, r.Alternatives);                                                    // 期待 85（同じ行の列。別シートの詳細は合わせる）+ 5（枝番の行）+ 2（別シート）。更新の 2 件の案 2 を含む
        Assert.Contains(r.Warnings, w => w.Contains("状態「要確認」"));
        Assert.Contains(r.Warnings, w => w.Contains("状態が読めません"));
        Assert.Contains(r.Warnings, w => w.Contains("F2611_009"));                           // 存在しない ID は取り込まず警告
        var snap = LedgerStore.Load(d);
        Assert.Equal(53, snap.Discussions.Count);
        Assert.DoesNotContain(LedgerValidator.Check(snap), x => x.Severity == Severity.Error);
        // 案の書き方 3 通り: 枝番の行（Q&A）・同じ行の列（Q&A_2610）・別シート（Q&A No 8）
        var branch = snap.Discussions.Values.First(q => q.Source is { Sheet: "Q&A", No: "2" });
        Assert.Equal(["Q2611_" + branch.Id[^3..] + "-A", "Q2611_" + branch.Id[^3..] + "-B", "Q2611_" + branch.Id[^3..] + "-C"], branch.Alternatives.Select(a => a.Id));
        var cols = snap.Discussions.Values.First(q => q.Source is { Sheet: "Q&A_2610", No: "6" });
        Assert.Equal(QStatus.Decided, cols.Status);
        Assert.Equal(3, cols.Alternatives.Count);
        Assert.Equal(Outcome.Adopted, cols.Alternatives.Single(a => a.Id == cols.Decision!.Alternative).Outcome);   // 採用した案は「案」シートの採否から
        Assert.Contains(cols.Alternatives, a => a.Pros is not null);                                                // 別シートの詳細が列の案に合わさっている
        Assert.All(cols.Alternatives.Where(a => a.Outcome == Outcome.Rejected), a => Assert.False(string.IsNullOrEmpty(a.RejectedReason)));
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Reimport_is_a_no_op_until_the_source_changes_then_updates_and_flags_needs_review()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        const string csv = "No,日付,質問者,質問,回答者,回答,状態,関連ID\n1,2026-11-01,開発,古い質問,,,未回答,F2611_001\n";
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-qaci-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "q.csv");
        File.WriteAllText(file, csv, new UTF8Encoding(true));
        var profile = QaProfile.Parse("p", CsvProfile);
        var r1 = QaOps.Import(s, profile, QaTableReader.Read(file), "q.csv", QSourceKind.Csv);
        Assert.Equal((1, 0, 0), (r1.Created.Count, r1.Updated.Count, r1.Skipped));
        var r2 = QaOps.Import(s, profile, QaTableReader.Read(file), "q.csv", QSourceKind.Csv);
        Assert.Equal((0, 0, 1), (r2.Created.Count, r2.Updated.Count, r2.Skipped));
        File.WriteAllText(file, csv.Replace("未回答,", "案提示・決定待ち,").Replace("古い質問", "新しい質問"), new UTF8Encoding(true));
        var r3 = QaOps.Import(s, profile, QaTableReader.Read(file), "q.csv", QSourceKind.Csv);
        Assert.Equal((0, 1, 0), (r3.Created.Count, r3.Updated.Count, r3.Skipped));
        var q = LedgerStore.Load(d).Discussions[r1.Created[0].Id];
        Assert.Equal("新しい質問", q.Question);
        Assert.Equal(QStatus.Proposed, q.Status);
        Assert.NotNull(q.NeedsReview);
        Assert.Equal(2, q.History.Count(h => h.Field == "status"));
        Directory.Delete(dir, true);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void A_status_decided_by_a_person_is_not_overwritten_by_a_reimport()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-qaci-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "q.csv");
        File.WriteAllText(file, "No,日付,質問者,質問,回答者,回答,状態,関連ID\n1,2026-11-01,開発,質問,,,案提示・決定待ち,\n1-A,,開発,（案）甲,,メリット: 良い／結果: 未決,,\n1-B,,開発,（案）乙,,メリット: 速い,,\n", new UTF8Encoding(true));
        var profile = QaProfile.Parse("p", CsvProfile);
        var id = QaOps.Import(s, profile, QaTableReader.Read(file), "q.csv", QSourceKind.Csv).Created[0].Id;
        QaOps.Decide(s, id, "A", "利用者代表", "2026-11-02", null);
        File.WriteAllText(file, "No,日付,質問者,質問,回答者,回答,状態,関連ID\n1,2026-11-01,開発,質問を直した,,,未回答,\n1-A,,開発,（案）甲,,メリット: 良い／結果: 未決,,\n1-B,,開発,（案）乙,,メリット: 速い,,\n", new UTF8Encoding(true));
        var r = QaOps.Import(s, profile, QaTableReader.Read(file), "q.csv", QSourceKind.Csv);
        Assert.Contains(r.Warnings, w => w.Contains("手動で直してください"));
        var q = LedgerStore.Load(d).Discussions[id];
        Assert.Equal(QStatus.Decided, q.Status);
        Assert.Equal($"{id}-A", q.Decision!.Alternative);
        Assert.Equal("質問を直した", q.Question);
        Directory.Delete(dir, true);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Decide_marks_the_adopted_alternative_and_rejects_the_others_and_rejects_unknown_alternatives()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        QaOps.Import(s, SampleProfile(), QaTableReader.Read(Qa("FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var q = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed);
        Assert.Throws<LedgerRequestException>(() => QaOps.Decide(s, q.Id, "Z", null, null, null));
        Assert.Throws<LedgerRequestException>(() => QaOps.Decide(s, q.Id, "A", null, "昨日", null));
        var after = QaOps.Decide(s, q.Id, "A", "利用者代表", "2026-11-09", "メモ");
        Assert.Equal(QStatus.Decided, after.Status);
        Assert.Equal(Outcome.Adopted, after.Alternatives.Single(a => a.Id == $"{q.Id}-A").Outcome);
        Assert.All(after.Alternatives.Where(a => a.Id != $"{q.Id}-A"), a => Assert.Equal(Outcome.Rejected, a.Outcome));
        Assert.Null(after.NeedsReview);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Wait_needs_an_open_discussion_and_an_item_not_yet_implemented()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        var before = LedgerStore.Load(d).ChangeRequests["C2611_001"];
        var item = before.Items.First(i => i.Status == ItemStatus.NotStarted && i.Kind == ItemKind.Impact);   // C2611_001-03（影響確認・未着手）
        Assert.Throws<LedgerRequestException>(() => QaOps.Wait(s, item.Id, "Q2611_001"));    // 決定済みの協議は待ちの根拠にならない
        Assert.Throws<LedgerRequestException>(() => QaOps.Wait(s, "C2611_001-01", "Q2611_002")); // 実装済みのアイテム
        var cr = QaOps.Wait(s, item.Id, "Q2611_002");
        var it = cr.Items.Single(i => i.Id == item.Id);
        Assert.Equal(ItemStatus.Waiting, it.Status);
        Assert.Contains("Q2611_002", it.WaitingFor);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Profile_errors_name_the_missing_piece()
    {
        var e1 = Assert.Throws<QaImportException>(() => QaProfile.Parse("p", "format: 1\n"));
        Assert.Contains("sheets", e1.Message);
        var e2 = Assert.Throws<QaImportException>(() => QaProfile.Parse("p", "sheets:\n  - name: \"x\"\n    columns: { no: \"No\" }\n"));
        Assert.Contains("question", e2.Message);
        var e3 = Assert.Throws<QaImportException>(() => QaProfile.Parse("p", "sheets:\n  - name: \"x\"\n    columns: { no: \"No\", question: \"Q\", bogus: \"B\" }\n"));
        Assert.Contains("bogus", e3.Message);
        // 見出しが表に無ければ、その文字を示して止まる
        var t = new QaTable("x", [["No", "質問"]]);
        var p = QaProfile.Parse("p", "sheets:\n  - name: \"x\"\n    columns: { no: \"No\", question: \"質問\", status: \"状態\" }\n");
        var d = TmpCopy.Ledger("traceloop-qa-");
        var err = Assert.Throws<QaImportException>(() => QaImporter.Plan(LedgerStore.Load(d), p, [t], "x.xlsx", QSourceKind.Excel, new OpContext("a", "u", DateTimeOffset.Now)));
        Assert.Contains("状態", err.Message);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Release_reflects_a_decision_into_the_blocked_items_and_clears_the_wait()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        QaOps.Import(s, SampleProfile(), QaTableReader.Read(Qa("FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var q = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed).Id;
        QaOps.Wait(s, "C2611_001-03", q);
        Assert.Throws<LedgerRequestException>(() => QaOps.Release(s));                         // まだ決定していないので解除できない
        QaOps.Decide(s, q, "A", "利用者代表", "2026-11-09", null);
        Assert.Contains(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Code == "W_RELEASE");   // 解除漏れ
        var ids = QaOps.Release(s);
        Assert.Equal(["C2611_001-03"], ids);
        var it = LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(i => i.Id == "C2611_001-03");
        Assert.Equal((ItemStatus.NotStarted, $"{q}-A"), (it.Status, it.DecidedBy));
        Assert.Empty(it.WaitingFor);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Code == "W_RELEASE");
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        Assert.Throws<LedgerRequestException>(() => QaOps.Release(s));                         // 2 回目は解除するものが無い
        TmpCopy.Rm(d);
    }

    // ---- 案の無い協議・決める前の扱い（0.57A） ----
    static (string Dir, LedgerSession Session, string NoAlt) Imported()
    {
        var d = TmpCopy.Ledger("traceloop-qa-");
        var s = Session(d);
        QaOps.Import(s, SampleProfile(), QaTableReader.Read(Qa("FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var id = LedgerStore.Load(d).Discussions.Values.OrderBy(x => x.Id, StringComparer.Ordinal).First(x => x.Status == QStatus.Unanswered && x.Alternatives.Count == 0).Id;
        return (d, s, id);
    }

    [Fact]
    public void Answer_without_alternatives_makes_it_answered_and_with_alternatives_keeps_the_decision_open()
    {
        var (d, s, q) = Imported();
        Assert.Throws<LedgerRequestException>(() => QaOps.Answer(s, q, "  ", null, null));
        var a = QaOps.Answer(s, q, "90 日で足りる", "利用者代表", "2026/11/09");
        Assert.Equal((QStatus.Answered, "90 日で足りる", "利用者代表", "2026-11-09"), (a.Status, a.Answer, a.Answered!.By, a.Answered.At));
        Assert.Equal("回答を記録", LedgerStore.Load(d).Discussions[q].History.Last().Reason);
        QaOps.Answer(s, q, "やはり 120 日", null, null);                                   // 回答済みの更新（状態はそのまま）
        Assert.Equal(("やはり 120 日", QStatus.Answered), (LedgerStore.Load(d).Discussions[q].Answer, LedgerStore.Load(d).Discussions[q].Status));
        // 案のある協議: 回答は書けるが、決まったことにはならない
        var withAlts = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed);
        var b = QaOps.Answer(s, withAlts.Id, "A が有力", null, null);
        Assert.Equal((QStatus.Proposed, null), (b.Status, b.Decision));
        // 決定済みには書けない
        var decided = QaOps.Decide(s, withAlts.Id, "A", null, null, null);
        Assert.Throws<LedgerRequestException>(() => QaOps.Answer(s, decided.Id, "x", null, null));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Proceed_records_the_reason_and_is_refused_when_alternatives_exist()
    {
        var (d, s, q) = Imported();
        var proposed = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed).Id;
        Assert.Throws<LedgerRequestException>(() => QaOps.Proceed(s, proposed, null));      // 案がある
        var r = QaOps.Proceed(s, q, "着手できる");
        Assert.Equal(QStatus.Answered, r.Status);
        Assert.Equal("追加回答なしで進める: 着手できる", LedgerStore.Load(d).Discussions[q].History.Last().Reason);
        Assert.Throws<LedgerRequestException>(() => QaOps.Proceed(s, q, null));             // すでに回答済み
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Defer_and_withdraw_need_a_reason_and_write_the_fields_the_schema_requires()
    {
        var (d, s, q) = Imported();
        Assert.Throws<LedgerRequestException>(() => QaOps.Defer(s, q, " ", null));
        Assert.Throws<LedgerRequestException>(() => QaOps.Defer(s, q, "来月", "いつか"));       // 日付の形
        var df = QaOps.Defer(s, q, "来月決める", "2026-12-01");
        Assert.Equal((QStatus.Deferred, "2026-12-01", "来月決める"), (df.Status, df.Deferred!.Until, df.Deferred.Reason));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        Assert.Throws<LedgerRequestException>(() => QaOps.Withdraw(s, q, ""));
        var w = QaOps.Withdraw(s, q, "要らなくなった");
        Assert.Equal((QStatus.Withdrawn, "要らなくなった", null), (w.Status, w.WithdrawnReason, w.Deferred));
        Assert.Throws<LedgerRequestException>(() => QaOps.Withdraw(s, q, "もう一度"));
        Assert.Throws<LedgerRequestException>(() => QaOps.AddAlternative(s, q, "案", null, null));   // 取り下げ済みには足せない
        var decided = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed).Id;
        QaOps.Decide(s, decided, "A", null, null, null);
        Assert.Throws<LedgerRequestException>(() => QaOps.Withdraw(s, decided, "x"));        // 決定済みは取り下げない
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void AddAlternative_numbers_the_next_letter_and_lets_the_decision_be_made()
    {
        var (d, s, q) = Imported();
        var a = QaOps.AddAlternative(s, q, "保存期間は 90 日", "容量が読める", "短い");
        var b = QaOps.AddAlternative(s, q, "保存期間は 1 年", null, null);
        Assert.Equal(($"{q}-A", $"{q}-B"), (a.Id, b.Id));
        var got = LedgerStore.Load(d).Discussions[q];
        Assert.Equal(QStatus.Proposed, got.Status);
        Assert.Equal("容量が読める", got.Alternatives[0].Pros);
        Assert.Null(got.Alternatives[1].Pros);
        var decided = QaOps.Decide(s, q, "B", null, null, null);
        Assert.Equal($"{q}-B", decided.Decision!.Alternative);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Release_also_clears_the_wait_when_the_discussion_is_answered_or_withdrawn()
    {
        var (d, s, q) = Imported();
        QaOps.Wait(s, "C2611_001-03", q);
        QaOps.Proceed(s, q, null);
        Assert.Contains(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Code == "W_RELEASE");   // 回答済みなのに協議待ちのまま
        Assert.Contains("C2611_001-03", QaOps.Release(s, null, q));                                  // 見本の台帳でもともと待っているアイテムも一緒に解除される
        var it = LedgerStore.Load(d).ChangeRequests["C2611_001"].Items.Single(i => i.Id == "C2611_001-03");
        Assert.Equal((ItemStatus.NotStarted, null), (it.Status, it.DecidedBy));                      // 採用案は無いので decided_by は書かない
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Code == "W_RELEASE");
        TmpCopy.Rm(d);
    }

    [Fact]
    public void Reopen_returns_a_withdrawn_or_deferred_discussion_to_discussion_with_a_reason()
    {
        var (d, s, q) = Imported();
        Assert.Throws<LedgerRequestException>(() => QaOps.Reopen(s, q, "x"));                 // 未回答は対象外
        QaOps.Answer(s, q, "いったん回答", null, null);
        QaOps.Withdraw(s, q, "不要と思った");
        Assert.Throws<LedgerRequestException>(() => QaOps.Reopen(s, q, " "));                 // 理由が要る
        var r = QaOps.Reopen(s, q, "やはり決める必要がある");
        Assert.Equal((QStatus.Unanswered, null, "いったん回答"), (r.Status, r.WithdrawnReason, r.Answer));   // 案が無い → 未回答。回答の文は残る
        Assert.Equal("再協議: やはり決める必要がある", LedgerStore.Load(d).Discussions[q].History.Last().Reason);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
        // 案がある協議は、案提示・決定待ちに戻る。保留からも戻せる。取り下げ直すこともできる（履歴は積み上がる）
        var withAlts = LedgerStore.Load(d).Discussions.Values.First(x => x.Status == QStatus.Proposed).Id;
        QaOps.Defer(s, withAlts, "来月", "2026-12-01");
        var back = QaOps.Reopen(s, withAlts, "時期になった");
        Assert.Equal((QStatus.Proposed, null), (back.Status, back.Deferred));
        QaOps.Withdraw(s, q, "やっぱり不要");
        Assert.Equal(QStatus.Withdrawn, LedgerStore.Load(d).Discussions[q].Status);
        Assert.Equal(["回答済み（決定不要）", "取り下げ", "未回答", "取り下げ"], LedgerStore.Load(d).Discussions[q].History.Where(h => h.Field == "status").Select(h => h.To!).Skip(1).ToArray());
        // 取り下げたときに解除したアイテムの待ちは、再協議に戻しても自動では戻らない
        var d2 = TmpCopy.Ledger("traceloop-qa-"); var s2 = Session(d2);
        QaOps.Import(s2, SampleProfile(), QaTableReader.Read(Qa("FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        QaOps.Wait(s2, "C2611_001-03", q);
        QaOps.Withdraw(s2, q, "不要"); QaOps.Release(s2, null, q); QaOps.Reopen(s2, q, "戻す");
        Assert.Empty(LedgerStore.Load(d2).ChangeRequests["C2611_001"].Items.Single(i => i.Id == "C2611_001-03").WaitingFor);
        TmpCopy.Rm(d); TmpCopy.Rm(d2);
    }
}
