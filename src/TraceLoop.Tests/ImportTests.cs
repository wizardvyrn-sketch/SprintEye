using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

/// <summary>取り込みファイル（traceloop-import/1）の読み取り・検査・取り込み、台帳の初期化、指示のひな形（spec 04 §4.7）。</summary>
public class ImportTests
{
    static string SamplePath => Path.Combine(TestSupport.RepoRoot(), "samples", "import", "example-import.yml");
    static string MiniSource => Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1");

    static (ImportPackage? Pkg, List<Diag> Diags) Read(string yaml, string name = "p.yml")
    {
        var d = new List<Diag>();
        var node = YamlCodec.Parse(yaml);
        return (ImportPackageReader.Read(node, name, d), d);
    }

    static ImportPackage ReadOk(string yaml)
    {
        var (p, d) = Read(yaml);
        Assert.True(p is not null, string.Join("\n", d.Select(x => x.ToString())));
        return p!;
    }

    static string NewLedger(out string dir)
    {
        dir = Path.Combine(Path.GetTempPath(), "traceloop-imp-" + Guid.NewGuid().ToString("N")[..8]);
        LedgerInit.Create(dir, "MiniApp", [new InitRoot("mini", MiniSource, Vcs.None)], "tester");
        return dir;
    }

    static ImportEnv NoLedger(string? source = null) => new() { RootPaths = source is null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["mini"] = source } };

    [Fact]
    public void The_sample_package_reads_checks_clean_against_the_source_and_reports_coverage()
    {
        var pkg = ReadOk(File.ReadAllText(SamplePath));
        Assert.Equal((3, 2, 5, 1), (pkg.Features.Count, pkg.Changes.Count, pkg.Changes.Sum(c => c.Items.Count), pkg.Questions.Count));
        var diags = ImportCheck.Run(pkg, "example-import.yml", NoLedger(MiniSource));
        Assert.DoesNotContain(diags, d => d.Severity == Severity.Error);
        Assert.DoesNotContain(diags, d => d.Code is "W_IMPORT_PATH" or "W_IMPORT_HINT" or "W_IMPORT_SECRET");
        var cov = Assert.Single(diags, d => d.Code == "I_IMPORT_COVERAGE");
        Assert.Contains("結び付いたのは", cov.Message);
        Assert.DoesNotContain(diags, d => d.Code == "W_IMPORT_EMPTY");   // 追加テストは target が無くてもよい
    }

    [Fact]
    public void Unknown_keys_bad_values_and_bad_paths_are_reported_with_lines()
    {
        var (p, d) = Read("format: \"traceloop-import/1\"\nroot: \"mini\"\nfeatures:\n  - key: \"a b\"\n    name: \"x\"\n    files: [\"/abs/x.cs\", \"../up.cs\"]\n    surprise: 1\nchanges:\n  - key: \"c1\"\n    title: \"t\"\n    status: \"完了済\"\n");
        Assert.Null(p);
        Assert.Contains(d, x => x.Message.Contains("key は英数字"));
        Assert.Contains(d, x => x.Message.Contains("絶対パス"));
        Assert.Contains(d, x => x.Message.Contains("'..'"));
        Assert.Contains(d, x => x.Message.Contains("未知の項目 'surprise'"));
        Assert.Contains(d, x => x.Message.Contains("'完了済' は使えません"));
        Assert.All(d, x => Assert.True(x.Line > 0));
    }

    [Fact]
    public void A_newer_or_missing_format_is_rejected()
    {
        Assert.Contains(Read("format: \"traceloop-import/2\"\nroot: \"m\"\n").Diags, x => x.Message.Contains("traceloop-import/1 だけ"));
        Assert.Contains(Read("root: \"m\"\n").Diags, x => x.Message.Contains("必須の項目 'format'"));
        Assert.Contains(Read("format: \"foo\"\nroot: \"m\"\n").Diags, x => x.Message.Contains("format は"));
    }

    [Fact]
    public void Semantic_check_finds_bad_refs_states_duplicates_and_secrets()
    {
        var pkg = ReadOk("""
            format: "traceloop-import/1"
            root: "mini"
            features:
              - key: "f1"
                name: "機能"
                files: ["src/MiniApp.Core/Nothing.cs"]
              - key: "f1"
                name: "重複"
            changes:
              - key: "c1"
                title: "題"
                status: "中止"
                features: ["nope"]
                questions: ["q-x"]
                items:
                  - key: "i1"
                    summary: "要約"
                    status: "確認済み"
                    target: { file: "src/MiniApp.Core/MemoService.cs", hint: "NoSuchMethod" }
                  - key: "i1"
                    summary: "password = hunter2hunter2"
                    status: "対象外"
                  - key: "i3"
                    summary: "同じ場所"
                    target: { file: "src/MiniApp.Core/MemoService.cs", hint: "NoSuchMethod" }
            """);
        var diags = ImportCheck.Run(pkg, "p.yml", NoLedger(MiniSource));
        string All() => string.Join("\n", diags.Select(d => $"{d.Code} {d.Path} {d.Message}"));
        Assert.True(diags.Any(d => d.Code == "E_RULE" && d.Message.Contains("key 'f1' が重なっています")), All());
        Assert.True(diags.Any(d => d.Code == "E_RULE" && d.Message.Contains("アイテムの key 'i1'")), All());
        Assert.True(diags.Any(d => d.Code == "E_RULE" && d.Path == "changes[0].status" && d.Message.Contains("中止は取り込み後")), All());
        Assert.True(diags.Any(d => d.Code == "E_REF" && d.Message.Contains("'nope'")), All());
        Assert.True(diags.Any(d => d.Code == "E_REF" && d.Message.Contains("'q-x'")), All());
        Assert.True(diags.Any(d => d.Code == "E_RULE" && d.Message.Contains("確認済み")), All());
        Assert.True(diags.Any(d => d.Code == "E_RULE" && d.Message.Contains("reason")), All());
        Assert.True(diags.Any(d => d.Code == "W_IMPORT_PATH" && d.Message.Contains("Nothing.cs")), All());
        Assert.True(diags.Any(d => d.Code == "W_IMPORT_HINT" && d.Message.Contains("NoSuchMethod")), All());
        Assert.True(diags.Any(d => d.Code == "W_IMPORT_SECRET"), All());
        Assert.True(diags.Any(d => d.Code == "W_IMPORT_DUP"), All());
        Assert.DoesNotContain("hunter2", All());   // 見つかった値は出さない
    }

    [Theory]
    [InlineData("MemoService.Archive", "Archive")]
    [InlineData("MemoService.Search(string keyword)", "Search")]
    [InlineData("List<Memo>.Add", "Add")]
    [InlineData("ログイン処理", null)]            // 日本語の説明文は記号名として探さない
    [InlineData("MemoService.cs", null)]          // ファイル名の拡張子を記号名にしない
    [InlineData("Views/Main.xaml", null)]
    public void Hint_identifier_picks_the_last_symbol_name_only_for_ascii_names(string hint, string? expected) =>
        Assert.Equal(expected, ImportCheck.HintIdentifier(hint));

    [Fact]
    public void Hints_in_japanese_or_file_names_raise_no_warning_against_the_source()
    {
        var pkg = ReadOk("""
            format: "traceloop-import/1"
            root: "mini"
            changes:
              - key: "c"
                title: "t"
                items:
                  - key: "i1"
                    summary: "s"
                    target: { file: "src/MiniApp.Core/MemoService.cs", hint: "メモ登録の処理" }
                  - key: "i2"
                    summary: "s"
                    target: { file: "src/MiniApp.Core/MemoService.cs", hint: "MemoService.cs" }
            """);
        Assert.DoesNotContain(ImportCheck.Run(pkg, "p.yml", NoLedger(MiniSource)), d => d.Code == "W_IMPORT_HINT");
    }

    [Fact]
    public void Check_without_a_ledger_cannot_resolve_ledger_ids_but_accepts_the_shape()
    {
        var pkg = ReadOk("format: \"traceloop-import/1\"\nroot: \"mini\"\nchanges:\n  - key: \"c1\"\n    title: \"t\"\n    features: [\"F2611_001\"]\n    items:\n      - key: \"i\"\n        summary: \"s\"\n        target: { file: \"src/MiniApp.Core/MemoService.cs\" }\n");
        Assert.DoesNotContain(ImportCheck.Run(pkg, "p.yml", NoLedger(MiniSource)), d => d.Severity == Severity.Error);   // 台帳がなければ F ID は確かめない
    }

    [Fact]
    public void Import_creates_features_changes_items_and_questions_with_ids_history_and_a_valid_ledger()
    {
        NewLedger(out var dir);
        var pkg = ReadOk(File.ReadAllText(SamplePath));
        var s = new LedgerSession(dir, userName: () => "tester");
        var res = ImportOps.Apply(s, pkg, "example-import.yml");
        Assert.Equal((3, 2, 5, 1), (res.CreatedOf("機能"), res.CreatedOf("変更要求"), res.CreatedOf("アイテム"), res.CreatedOf("協議")));
        var snap = LedgerStore.Load(dir);
        Assert.DoesNotContain(LedgerValidator.Check(snap), d => d.Severity == Severity.Error);
        var yymm = TestClock.Yymm;
        var f = snap.Features[$"F{yymm}_001"];
        Assert.Equal(("memo-core", RecordStatus.Active), (f.ImportKey, f.Status));
        Assert.Equal(OriginKind.Manual, f.Origin!.Kind);
        Assert.Equal("src/MiniApp.Core/", Assert.Single(f.Scope!.Include).File);
        Assert.Equal(HistoryCause.Import, Assert.Single(f.History).Cause);
        var c = snap.ChangeRequests[$"C{yymm}_001"];
        Assert.Equal((CrStatus.InProgress, "task-1"), (c.Status, c.ImportKey));
        Assert.Equal(["REQ-001"], c.ExternalRefs);
        Assert.Equal([f.Id], c.Starts.Select(x => x.Feature!).ToArray());
        Assert.Equal([$"Q{yymm}_001"], c.Questions);
        Assert.Equal(3, c.Items.Count);
        var i1 = c.Items[0];
        Assert.Equal(($"C{yymm}_001-01", ItemKind.Change, f.Id), (i1.Id, i1.Kind, i1.Function));
        Assert.Equal(("src/MiniApp.Core/MemoService.cs", "MemoService.Archive", null), (i1.Anchor!.File, i1.Anchor.Locator, i1.Anchor.Symbol));   // 記号名は locator（照合しない）
        Assert.Equal(ItemKind.Impact, c.Items[1].Kind);
        Assert.Null(c.Items[2].Anchor);
        var c2 = snap.ChangeRequests[$"C{yymm}_002"];
        Assert.Equal([ItemStatus.Implemented, ItemStatus.OutOfScope], c2.Items.Select(i => i.Status).ToArray());
        Assert.Equal("保管先はメモリのみで影響しない", c2.Items[1].Reason);
        var q = snap.Discussions[$"Q{yymm}_001"];
        Assert.Equal((QStatus.Unanswered, "q-1"), (q.Status, q.ImportKey));
        Assert.Equal(f.Id, Assert.Single(q.Refs).To);
        Assert.Equal(3L, snap.Seq!.Counters["F"][yymm]);   // 採番も同じ操作で進む
        Assert.Equal(2L, snap.Seq.Counters["C"][yymm]);
        Assert.Equal(1L, snap.Seq.Counters["Q"][yymm]);
        // 取り込んだ台帳は点検（sweep）でも壊れない
        LedgerSweep.Run(snap, DateOnly.FromDateTime(TestClock.Now.DateTime));
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Reimport_skips_existing_keys_never_overwrites_and_adds_only_new_items_to_an_existing_change()
    {
        NewLedger(out var dir);
        var s = new LedgerSession(dir, userName: () => "tester");
        ImportOps.Apply(s, ReadOk(File.ReadAllText(SamplePath)), "example-import.yml");
        var yymm = TestClock.Yymm;
        // 人が台帳で直す（名前の変更・状態の変更）
        FeatureOps.Rename(s, $"F{yymm}_001", "人が直した名前");
        ItemOps.SetStatus(s, $"C{yymm}_001-01", ItemStatus.Implemented);

        var res = ImportOps.Apply(s, ReadOk(File.ReadAllText(SamplePath)), "example-import.yml");
        Assert.Empty(res.Created);                                     // 何も増えない
        Assert.Equal(3, res.SkippedOf("機能"));
        var snap = LedgerStore.Load(dir);
        Assert.Equal("人が直した名前", snap.Features[$"F{yymm}_001"].Name);       // 上書きされない
        Assert.Equal(ItemStatus.Implemented, snap.ChangeRequests[$"C{yymm}_001"].Items[0].Status);

        // 同じ変更要求の key に、新しい key のアイテムを足すと、そのアイテムだけ入る。機能は前のファイルの key で参照できる
        var more = ReadOk("format: \"traceloop-import/1\"\nroot: \"mini\"\nchanges:\n  - key: \"task-1\"\n    title: \"題名が変わっても無視される\"\n    items:\n      - key: \"task-1-4\"\n        summary: \"追加の影響個所\"\n        feature: \"memo-report\"\n        target: { file: \"src/MiniApp.Report/MemoReport.cs\" }\n");
        var res2 = ImportOps.Apply(s, more, "more.yml");
        Assert.Equal(("アイテム", $"C{yymm}_001-04"), (res2.Created.Single().Kind, res2.Created.Single().Id));
        snap = LedgerStore.Load(dir);
        Assert.Equal(4, snap.ChangeRequests[$"C{yymm}_001"].Items.Count);
        Assert.Equal(snap.Features.Values.Single(f => f.ImportKey == "memo-report").Id, snap.ChangeRequests[$"C{yymm}_001"].Items[3].Function);
        Assert.NotEqual("題名が変わっても無視される", snap.ChangeRequests[$"C{yymm}_001"].Title);
        Assert.DoesNotContain(LedgerValidator.Check(snap), d => d.Severity == Severity.Error);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Apply_with_errors_writes_nothing()
    {
        NewLedger(out var dir);
        var before = LedgerStore.Load(dir).FileHash.OrderBy(x => x.Key).ToList();
        var bad = ReadOk("format: \"traceloop-import/1\"\nroot: \"nosuchroot\"\nfeatures:\n  - key: \"f\"\n    name: \"x\"\n");
        var ex = Assert.Throws<LedgerRequestException>(() => ImportOps.Apply(new LedgerSession(dir), bad, "bad.yml"));
        Assert.Contains("何も書きませんでした", ex.Message);
        Assert.Equal(before, LedgerStore.Load(dir).FileHash.OrderBy(x => x.Key).ToList());
        Assert.False(Directory.EnumerateFiles(Path.Combine(dir, "features")).Any());
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Import_into_a_closed_change_adds_no_items()
    {
        NewLedger(out var dir);
        var s = new LedgerSession(dir, userName: () => "tester");
        ImportOps.Apply(s, ReadOk(File.ReadAllText(SamplePath)), "example-import.yml");
        var yymm = TestClock.Yymm;
        var snap = LedgerStore.Load(dir);
        // 閉じた変更要求（台帳の読み書きの外で、YAML を直接直して再現）
        var path = Path.Combine(dir, "changes", $"C{yymm}_002.yml");
        var yaml = File.ReadAllText(path).Replace("status: \"対応中\"", "status: \"完了\"\nclosed: { by: \"u\", at: \"2026-11-10T10:00:00+09:00\", forced: true, reason: \"テスト\" }");
        File.WriteAllText(path, yaml);
        var more = ReadOk("format: \"traceloop-import/1\"\nroot: \"mini\"\nchanges:\n  - key: \"task-2\"\n    title: \"t\"\n    items:\n      - key: \"task-2-9\"\n        summary: \"s\"\n        target: { file: \"src/MiniApp.Core/MemoService.cs\" }\n");
        var res = ImportOps.Apply(s, more, "more.yml");
        Assert.Empty(res.Created);
        Assert.Equal(2, LedgerStore.Load(dir).ChangeRequests[$"C{yymm}_002"].Items.Count);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Init_creates_a_valid_ledger_refuses_existing_and_non_empty_folders_and_a_ledger_inside_the_source()
    {
        NewLedger(out var dir);
        var snap = LedgerStore.Load(dir);
        Assert.Equal("MiniApp", snap.Config!.System);
        Assert.Equal(("mini", Vcs.None), (snap.Config.Roots[0].Name, snap.Config.Roots[0].Scm));
        Assert.Equal(Path.GetFullPath(MiniSource), snap.Local!.Roots["mini"]);
        Assert.Equal("tester", snap.Local.UserName);
        Assert.DoesNotContain(LedgerValidator.Check(snap), d => d.Severity == Severity.Error);
        var roots = new[] { new InitRoot("mini", MiniSource, Vcs.None) };
        Assert.Contains("すでに台帳", Assert.Throws<LedgerRequestException>(() => LedgerInit.Create(dir, "X", roots, null)).Message);
        var busy = Path.Combine(Path.GetTempPath(), "traceloop-busy-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(busy); File.WriteAllText(Path.Combine(busy, "a.txt"), "x");
        Assert.Contains("空ではない", Assert.Throws<LedgerRequestException>(() => LedgerInit.Create(busy, "X", roots, null)).Message);
        Assert.Contains("ソースの中", Assert.Throws<LedgerRequestException>(() => LedgerInit.Create(Path.Combine(MiniSource, "ledger-inside"), "X", roots, null)).Message);
        Assert.False(Directory.Exists(Path.Combine(MiniSource, "ledger-inside")));
        Assert.Contains("見つかりません", Assert.Throws<LedgerRequestException>(() => LedgerInit.Create(Path.Combine(busy, "sub"), "X", [new InitRoot("a", Path.Combine(busy, "nope"), Vcs.None)], null)).Message);
        Assert.Contains("英数字", Assert.Throws<LedgerRequestException>(() => LedgerInit.Create(Path.Combine(busy, "sub2"), "X", [new InitRoot("Bad Name", MiniSource, Vcs.None)], null)).Message);
        Directory.Delete(busy, true);
        TmpCopy.Rm(dir);
    }

    [Fact]
    public void Prompt_templates_fill_every_placeholder_embed_the_format_and_keep_user_viewpoints()
    {
        var v = new PromptValues { Project = "Foo", Root = "app", SourcePath = @"D:\work\Foo", ManualFiles = ["tasks.xlsx"], OutFile = "out.yml", Viewpoints = ["帳票の影響も見る"] };
        var gen = PromptTemplates.Render("generate", v);
        var chk = PromptTemplates.Render("check", v);
        foreach (var t in new[] { gen, chk })
        {
            Assert.DoesNotContain("{{", t);
            Assert.Contains("traceloop-import/1", t);
            Assert.Contains(@"D:\work\Foo", t);
            Assert.Contains("帳票の影響も見る", t);
            Assert.Contains("`tasks.xlsx`", t);
        }
        Assert.Contains("trace import out.yml --check --source app=D:\\work\\Foo", gen);
        Assert.Contains("out.fixed.yml", chk);
        Assert.Contains("| 追加 1 | 帳票の影響も見る | 全件 |", chk);
        Assert.Contains(PromptTemplates.DefaultGenerateViewpoints[0], gen);
        Assert.Contains("<プロジェクト名>", PromptTemplates.Render("generate", new PromptValues()));   // 未指定は目に見える形で残す
        Assert.Throws<ArgumentException>(() => PromptTemplates.Render("nope", v));
    }

    [Fact]
    public void The_format_document_example_reads_and_checks_without_errors()
    {
        // 形式の説明の中の「最小の例」「全項目の例」は、そのまま読めること（説明と実装がずれたら落ちる）
        var text = PromptTemplates.Format();
        var blocks = System.Text.RegularExpressions.Regex.Matches(text, "```yaml\n(.*?)```", System.Text.RegularExpressions.RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(2, blocks.Count);
        foreach (var b in blocks)
        {
            var pkg = ReadOk(b);
            Assert.DoesNotContain(ImportCheck.Run(pkg, "doc.yml", NoLedger()), d => d.Severity == Severity.Error);
        }
    }

    [Fact]
    public void Already_finished_work_imports_as_cleaned_items_and_a_completed_cr_with_a_forced_mark_when_unfinished_items_remain()
    {
        NewLedger(out var dir);
        var s = new LedgerSession(dir, userName: () => "tester");
        var pkg = ReadOk("format: \"traceloop-import/1\"\nroot: \"mini\"\nchanges:\n"
            + "  - key: \"all\"\n    title: \"全部終わった\"\n    status: \"完了\"\n    items:\n      - key: \"a1\"\n        summary: \"済み\"\n        status: \"整理済み\"\n      - key: \"a2\"\n        summary: \"やらない\"\n        status: \"対象外\"\n        reason: \"不要\"\n"
            + "  - key: \"part\"\n    title: \"一部だけ\"\n    status: \"完了\"\n    items:\n      - key: \"b1\"\n        summary: \"未了\"\n");
        Assert.DoesNotContain(ImportCheck.Run(pkg, "x.yml", NoLedger(MiniSource)), x => x.Severity == Severity.Error);
        ImportOps.Apply(s, pkg, "x.yml");
        var snap = LedgerStore.Load(dir);
        var all = snap.ChangeRequests.Values.First(c => c.ImportKey == "all");
        Assert.Equal(CrStatus.Done, all.Status);
        Assert.Null(all.Closed!.Forced);
        Assert.Equal((ItemStatus.Verified, VerifyMethod.Cleanup), (all.Items[0].Status, all.Items[0].Verified!.Method));
        var part = snap.ChangeRequests.Values.First(c => c.ImportKey == "part");
        Assert.True(part.Closed!.Forced);
        Assert.DoesNotContain(LedgerValidator.Check(snap), x => x.Severity == Severity.Error);
        // 確認した記録の付く「確認済み」は取り込めない
        var bad = ReadOk("format: \"traceloop-import/1\"\nroot: \"mini\"\nchanges:\n  - key: \"c\"\n    title: \"t\"\n    items:\n      - key: \"i\"\n        summary: \"s\"\n        status: \"確認済み\"\n");
        Assert.Contains(ImportCheck.Run(bad, "x.yml", NoLedger(MiniSource)), x => x.Code == "E_RULE" && x.Message.Contains("整理済み"));
    }
}
