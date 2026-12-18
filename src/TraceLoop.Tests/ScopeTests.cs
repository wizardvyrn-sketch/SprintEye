using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Import;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Tests;

/// <summary>機能の範囲の点検（F。理由・点検の指摘・重なり）と、範囲を直す操作（E。<c>trace features scope</c>）。状態 × 場合の表は docs/review/scope-design-f-e-2026-12-13.md。</summary>
public class ScopeTests
{
    static AnalysisSymbol Fn(string type, string name, string file) =>
        new($"M:N.{type}.{name}", "関数", "p", file, $"T:N.{type}", "v1:" + new string('0', 12), null, null, null, Terms: name.ToLowerInvariant());

    static AnalysisGraph G(params AnalysisSymbol[] s) => new([.. s], [], [], [], []);

    static readonly AnalysisGraph Graph = G(Fn("A", "X", "src/Core/a.cs"), Fn("B", "Y", "src/Core/Sub/b.cs"), Fn("C", "Z", "src/Ui/c.cs"));

    static Anchor Folder(string d) => new() { Root = "app", File = d, Kind = AnchorKind.Other };
    static Anchor File(string f) => new() { Root = "app", File = f, Kind = AnchorKind.File };

    static Feature F(string id, Anchor[] inc, Anchor[]? exc = null, ScopeEntry[]? entries = null, RecordStatus st = RecordStatus.Active) =>
        new() { Id = id, Name = "n" + id, Status = st, Scope = new Scope(entries ?? [], inc, exc ?? []) };

    static Func<string, bool, DiskState> Disk(Dictionary<string, DiskState> m) => (p, _) => m.GetValueOrDefault(p, DiskState.Missing);

    // ---- F: 理由 ----
    [Fact]
    public void Reasons_tell_hit_not_analysed_missing_and_no_hit()
    {
        var disk = Disk(new() { ["docs/"] = DiskState.OnlyNonCs, ["src/Empty/"] = DiskState.HasCs });
        var f = F("F2611_001", [Folder("src/Core/"), File("README.md"), Folder("docs/"), Folder("src/Gone/"), Folder("src/Empty/")]);
        var r = ScopeInspect.Inspect(f, Graph, disk);
        Assert.Equal([ScopeReason.Hit, ScopeReason.NotAnalysed, ScopeReason.NotAnalysed, ScopeReason.Missing, ScopeReason.NoHit], r.Include.Select(h => h.Reason));
        Assert.Equal(2, r.FuncCount);
        Assert.False(r.AllNotAnalysed);
    }

    [Fact]
    public void Without_a_disk_probe_a_miss_is_no_hit_not_silently_not_analysed()
    {
        var r = ScopeInspect.Inspect(F("F2611_001", [Folder("docs/"), File("a/b.cs")]), Graph, null);
        Assert.Equal([ScopeReason.NoHit, ScopeReason.NoHit], r.Include.Select(h => h.Reason));
    }

    [Fact]
    public void A_scope_of_only_non_cs_files_is_all_not_analysed_and_one_entry_prevents_it()
    {
        Assert.True(ScopeInspect.Inspect(F("F2611_001", [File("a.xaml"), File("b.json")]), Graph).AllNotAnalysed);
        var entry = new ScopeEntry(new Anchor { Root = "app", File = "src/Ui/c.cs", Kind = AnchorKind.Function, Symbol = "M:N.C.Z" }, EntryKind.Main, Certainty.Certain);
        Assert.False(ScopeInspect.Inspect(F("F2611_001", [File("a.xaml")], null, [entry]), Graph).AllNotAnalysed);
        Assert.False(ScopeInspect.Inspect(F("F2611_001", [File("a.xaml"), Folder("src/Core/")]), Graph).AllNotAnalysed);    // 一部は当たる
    }

    [Fact]
    public void Overlaps_count_shared_functions_per_pair()
    {
        var o = ScopeInspect.Overlaps([F("F2611_001", [Folder("src/Core/")]), F("F2611_002", [Folder("src/Core/Sub/"), File("src/Ui/c.cs")]), F("F2611_003", [Folder("src/Ui/")])], Graph);
        Assert.Equal([("F2611_001", "F2611_002", 1), ("F2611_002", "F2611_003", 1)], o);
    }

    // ---- F: 点検 ----
    [Fact]
    public void Sweep_reports_no_hit_idle_exclude_overlap_and_not_analysed_only_when_the_graph_is_given()
    {
        var d = TmpCopy.Ledger("traceloop-scope-sweep-");
        var s = new LedgerSession(d, FixtureClock.Nov2026, userName: () => "tester");
        // 機能を 3 つ足す（取り込みの形: 含めるだけ・含める + 古い除く・C# 以外だけ）
        var pkg = ImportText($"""
            format: "traceloop-import/1"
            root: "app"
            features:
              - key: "s1"
                name: "コア"
                files: ["src/Core/", "src/Gone/"]
                exclude: ["src/Nothing/"]
              - key: "s2"
                name: "サブ"
                files: ["src/Core/Sub/"]
              - key: "s3"
                name: "画面定義"
                files: ["a.xaml"]
              - key: "s4"
                name: "空の置き場"
                files: ["src/Empty/"]
            """);
        ImportOps.Apply(s, pkg, "x.yml");
        var view = new AnalysisView("t", new Dictionary<string, string>(), new HashSet<string>(), Graph, Disk(new() { ["src/Core/"] = DiskState.HasCs, ["src/Core/Sub/"] = DiskState.HasCs, ["src/Gone/"] = DiskState.Missing, ["src/Empty/"] = DiskState.HasCs }));
        var found = LedgerSweep.Run(LedgerStore.Load(d), new DateOnly(2026, 11, 8), 14, new Dictionary<string, AnalysisView> { ["app"] = view });
        var codes = found.Where(x => x.Code.StartsWith("S_SCOPE")).Select(x => x.Code).ToList();
        Assert.Equal(2, codes.Count(c => c == "S_SCOPE_NO_HIT"));          // s1（見つからない）と s4（C# はあるが関数に当たらない）
        Assert.Contains("S_SCOPE_EXCLUDE_NO_HIT", codes);
        Assert.Contains("S_SCOPE_OVERLAP", codes);
        Assert.Contains("S_SCOPE_NOT_ANALYSED", codes);
        Assert.Equal(1, codes.Count(c => c == "S_SCOPE_NOT_ANALYSED"));
        // グラフが無い（古い呼び出し）ときは新しい指摘を出さない
        var plain = LedgerSweep.Run(LedgerStore.Load(d), new DateOnly(2026, 11, 8), 14, new Dictionary<string, AnalysisView> { ["app"] = view with { Graph = null } });
        Assert.DoesNotContain(plain, x => x.Code is "S_SCOPE_NO_HIT" or "S_SCOPE_EXCLUDE_NO_HIT" or "S_SCOPE_OVERLAP" or "S_SCOPE_NOT_ANALYSED");
    }

    static ImportPackage ImportText(string yaml)
    {
        var diags = new List<Diag>();
        var pkg = ImportPackageReader.ReadBytes(System.Text.Encoding.UTF8.GetBytes(yaml), "x.yml", diags);
        Assert.True(pkg is not null, string.Join("; ", diags.Select(x => x.Message)));
        return pkg!;
    }

    [Fact]
    public void Import_reads_exclude_and_writes_it_to_the_scope()
    {
        var d = TmpCopy.Ledger("traceloop-scope-imp-");
        var s = new LedgerSession(d, FixtureClock.Nov2026, userName: () => "tester");
        ImportOps.Apply(s, ImportText("format: \"traceloop-import/1\"\nroot: \"app\"\nfeatures:\n  - key: \"e1\"\n    name: \"機能\"\n    files: [\"src/A/\"]\n    exclude: [\"src/A/Old/\", \"src/A/x.cs\"]\n"), "x.yml");
        var f = LedgerStore.Load(d).Features.Values.First(f => f.ImportKey == "e1");
        Assert.Equal(["src/A/Old/", "src/A/x.cs"], f.Scope!.Exclude.Select(a => a.File));
        Assert.Equal([AnchorKind.Other, AnchorKind.File], f.Scope.Exclude.Select(a => a.Kind!.Value));
        var bad = new List<Diag>();
        Assert.Null(ImportPackageReader.ReadBytes(System.Text.Encoding.UTF8.GetBytes("format: \"traceloop-import/1\"\nroot: \"app\"\nfeatures:\n  - key: \"e1\"\n    name: \"n\"\n    exclude: [\"../x\"]\n"), "x.yml", bad));
        Assert.Contains(bad, x => x.Severity == Severity.Error);
    }

    // ---- E: 範囲を直す（純粋な部分。状態 × 場合の表）----
    static (Feature, ScopeEditResult) Apply(Feature f, ScopeEdit e, AnalysisGraph? g = null) { var r = ScopeEditor.Apply(f, e, "app", g ?? Graph, null); return (r.Next, r.Result); }
    static ScopeEdit Inc(params string[] x) => new(x, [], []);
    static ScopeEdit Exc(params string[] x) => new([], x, []);
    static ScopeEdit Rem(params string[] x) => new([], [], x);

    [Fact]
    public void Include_adds_and_reports_the_function_count_before_and_after()
    {
        var (n, r) = Apply(F("F2611_001", [Folder("src/Core/")]), Inc("src/Ui/"));
        Assert.Equal(2, r.Before); Assert.Equal(3, r.After);
        Assert.Equal(2, n.Scope!.Include.Count);
        Assert.Equal(AnchorKind.Other, n.Scope.Include[1].Kind);
    }

    [Fact]
    public void A_feature_without_a_scope_gets_one()
    {
        var f = new Feature { Id = "F2611_001", Name = "n", Status = RecordStatus.Active };
        var (n, _) = Apply(f, Inc("src/Core/a.cs"));
        Assert.Equal(["src/Core/a.cs"], n.Scope!.Include.Select(a => a.File));
        Assert.Equal(AnchorKind.File, n.Scope.Include[0].Kind);
    }

    [Fact]
    public void Already_included_is_unchanged_and_refused_when_nothing_changes_at_all()
    {
        var f = F("F2611_001", [Folder("src/Core/")]);
        var e = Assert.Throws<LedgerRequestException>(() => Apply(f, Inc("./src/Core/")));         // 書き方が違っても同じ指定（正規化）
        Assert.Contains("変更がありません", e.Message);
        var (_, r) = Apply(f, new ScopeEdit(["src/Core/", "src/Ui/"], [], []));                    // 1 つだけ新しい → 通る。もう 1 つは「変更なし」と出す
        Assert.Contains(r.Notes, x => x.StartsWith("変更なし"));
    }

    [Fact]
    public void An_include_that_is_currently_excluded_moves_and_vice_versa()
    {
        var f = F("F2611_001", [Folder("src/Core/")], [Folder("src/Ui/")]);
        var (n, r) = Apply(f, Inc("src/Ui/"));
        Assert.Empty(n.Scope!.Exclude); Assert.Equal(2, n.Scope.Include.Count);
        Assert.Contains(r.Notes, x => x.Contains("移しました"));
        var (m, r2) = Apply(f, Exc("src/Core/"));
        Assert.Empty(m.Scope!.Include); Assert.Equal(2, m.Scope.Exclude.Count);
        Assert.Contains(r2.Notes, x => x.Contains("移しました"));
    }

    [Fact]
    public void Remove_takes_out_of_either_list_and_refuses_unknown_or_entry()
    {
        var entry = new ScopeEntry(new Anchor { Root = "app", File = "src/Ui/c.cs", Kind = AnchorKind.Function, Symbol = "M:N.C.Z" }, EntryKind.Main, Certainty.Certain);
        var f = F("F2611_001", [Folder("src/Core/")], [File("src/Core/a.cs")], [entry]);
        var (n, _) = Apply(f, Rem("src/Core/a.cs"));
        Assert.Empty(n.Scope!.Exclude);
        var (m, _) = Apply(f, Rem("src/Core/"));
        Assert.Empty(m.Scope!.Include);
        Assert.Contains("ありません", Assert.Throws<LedgerRequestException>(() => Apply(f, Rem("src/None/"))).Message);
        Assert.Contains("入口", Assert.Throws<LedgerRequestException>(() => Apply(f, Rem("M:N.C.Z"))).Message);
        Assert.Single(n.Scope.Entries);                                                            // 入口は触らない
    }

    [Fact]
    public void Retired_features_and_bad_specs_are_refused()
    {
        Assert.Contains("有効な機能", Assert.Throws<LedgerRequestException>(() => Apply(F("F2611_001", [], null, null, RecordStatus.Retired), Inc("src/"))).Message);
        foreach (var bad in new[] { "/etc/x.cs", "C:\\x\\a.cs", "../a.cs", "a/../b.cs", "  " })
            Assert.Throws<LedgerRequestException>(() => Apply(F("F2611_001", []), Inc(bad)));
    }

    [Fact]
    public void Symbol_specs_need_the_analysis_and_get_their_file_from_it()
    {
        var f = F("F2611_001", [Folder("src/Core/")]);
        var (n, _) = Apply(f, Inc("T:N.C"));
        Assert.Equal("src/Ui/c.cs", n.Scope!.Include[1].File);
        Assert.Equal(AnchorKind.Type, n.Scope.Include[1].Kind);
        var (m, _) = Apply(f, Exc("M:N.A.X"));
        Assert.Equal(AnchorKind.Function, m.Scope!.Exclude[0].Kind);
        Assert.Throws<LedgerRequestException>(() => Apply(f, Inc("T:N.Nothing")));                 // 解析に無い記号は断る（ファイルが決まらない）
        Assert.Throws<LedgerRequestException>(() => ScopeEditor.Apply(f, Inc("T:N.C"), "app", null, null));   // 解析が無い
        // 解析が無くても、パスの指定は書ける。関数の数は出せない旨を警告に出す
        var r = ScopeEditor.Apply(f, Inc("src/Ui/"), "app", null, null).Result;
        Assert.Null(r.Before); Assert.Contains(r.Warnings, w => w.Contains("解析結果が無い"));
    }

    [Fact]
    public void Warnings_for_specs_that_hit_nothing_and_for_zero_functions()
    {
        var f = F("F2611_001", [Folder("src/Core/")]);
        var r = ScopeEditor.Apply(f, Inc("src/Nothing/"), "app", Graph, Disk(new())).Result;
        Assert.Contains(r.Warnings, w => w.Contains("src/Nothing/") && w.Contains("見つからない"));
        var z = ScopeEditor.Apply(f, Exc("src/Core/"), "app", Graph, null).Result;
        Assert.Equal(0, z.After);
        Assert.Contains(z.Warnings, w => w.Contains("0 件"));
    }

    // ---- E: 書く（トランザクション・履歴・2 回目）----
    [Fact]
    public void Set_writes_one_history_entry_with_counts_only_and_a_second_run_is_refused()
    {
        var d = TmpCopy.Ledger("traceloop-scope-set-");
        var s = new LedgerSession(d, FixtureClock.Nov2026, userName: () => "tester");
        var id = FeatureOps.Accept(s, "コア", null, [new FeatureOps.Draft("T:N.A", [], [Folder("src/Core/")])]).Id;
        var res = FeatureScopeOps.Set(s, id, Inc("src/Ui/"), "app", Graph);
        Assert.True(res.Written);
        var back = LedgerStore.Load(d).Features[id];
        Assert.Equal(2, back.Scope!.Include.Count);
        var h = back.History[^1];
        Assert.Equal(("scope", "含める 1・除く 0", "含める 2・除く 0"), (h.Field, h.From, h.To));
        Assert.DoesNotContain("src/Ui", h.To);
        Assert.Contains("変更がありません", Assert.Throws<LedgerRequestException>(() => FeatureScopeOps.Set(s, id, Inc("src/Ui/"), "app", Graph)).Message);
        Assert.Equal(back.History.Count, LedgerStore.Load(d).Features[id].History.Count);          // 断った操作は何も書かない
        Assert.Contains("台帳にありません", Assert.Throws<LedgerRequestException>(() => FeatureScopeOps.Set(s, "F9999_001", Inc("a/"), "app", Graph)).Message);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(d)), x => x.Severity == Severity.Error);
    }

    // ---- F: 地図 ----
    [Fact]
    public void Map_explains_an_empty_implementation_ring_and_calls_a_non_cs_scope_unlinked_not_a_gap()
    {
        var d = TmpCopy.Ledger("traceloop-scope-map-");
        var s = new LedgerSession(d, FixtureClock.Nov2026, userName: () => "tester");
        ImportOps.Apply(s, ImportText("format: \"traceloop-import/1\"\nroot: \"app\"\nfeatures:\n  - key: \"m1\"\n    name: \"消えた\"\n    files: [\"src/Gone/\", \"src/Core/\"]\n    exclude: [\"src/Core/\"]\n  - key: \"m2\"\n    name: \"定義だけ\"\n    files: [\"a.xaml\"]\n  - key: \"m3\"\n    name: \"ふつう\"\n    files: [\"src/Ui/\"]\n"), "x.yml");
        var disk = Disk(new() { ["src/Core/"] = DiskState.HasCs, ["src/Ui/"] = DiskState.HasCs });
        var m = TraceLoop.Bridge.MapBuilder.Build(LedgerStore.Load(d), "sys", Graph, "app", "良好", new DateOnly(2026, 11, 8), disk);
        var gone = m.Features.First(f => f.Name == "消えた");
        Assert.Equal("gap", gone.Ring.First(r => r.Key == "impl").State);
        Assert.Equal([("src/Gone/", "missing"), ("src/Core/", "excluded")], gone.ScopeNotes.Select(n => (n.Label, n.Reason)));
        Assert.False(gone.ScopeNotAnalysed);
        var xaml = m.Features.First(f => f.Name == "定義だけ");
        Assert.Equal("unlinked", xaml.Ring.First(r => r.Key == "impl").State);
        Assert.True(xaml.ScopeNotAnalysed);
        var ok = m.Features.First(f => f.Name == "ふつう");
        Assert.Equal("ok", ok.Ring.First(r => r.Key == "impl").State);
        Assert.Empty(ok.ScopeNotes);
    }

    static ScopeEntry Entry(string symbol, string file) => new(new Anchor { Root = "app", File = file, Kind = AnchorKind.Function, Symbol = symbol }, EntryKind.Main, Certainty.Certain);

    [Fact]
    public void Entry_points_that_match_nothing_are_reported_as_missing_or_no_hit()
    {
        var disk = Disk(new() { ["src/Core/a.cs"] = DiskState.HasCs });
        var r = ScopeInspect.Inspect(F("F2611_001", [], null, [Entry("M:N.A.X", "src/Core/a.cs"), Entry("M:N.A.Renamed", "src/Core/a.cs"), Entry("M:N.Z.W", "src/Gone.cs")]), Graph, disk);
        Assert.Equal([ScopeReason.Hit, ScopeReason.NoHit, ScopeReason.Missing], r.Entries.Select(h => h.Reason));
        Assert.Equal(["M:N.A.Renamed", "M:N.Z.W"], r.EntryMisses.Select(h => h.Label));
        Assert.Equal(1, r.FuncCount);
    }

    // 「抜け」には必ず理由が付く（入口だけの指定・指定なし・当たる関数はあるが入口が切れた、の 3 つ）
    [Fact]
    public void Map_gives_a_reason_for_every_gap_and_reports_a_lost_entry_point_even_when_other_functions_match()
    {
        var snap = new LedgerSnapshot { Dir = "" };
        snap.Features["F2611_001"] = F("F2611_001", [], null, [Entry("M:N.A.Renamed", "src/Core/a.cs")]);
        snap.Features["F2611_002"] = F("F2611_002", []);
        snap.Features["F2611_003"] = F("F2611_003", [Folder("src/Ui/")], null, [Entry("M:N.A.Renamed", "src/Core/a.cs")]);
        var m = TraceLoop.Bridge.MapBuilder.Build(snap, "sys", Graph, "app", "良好", new DateOnly(2026, 11, 8), null);
        Assert.Equal([("M:N.A.Renamed", "entryNoHit")], m.Features[0].ScopeNotes.Select(n => (n.Label, n.Reason)));
        Assert.Equal([("", "noScope")], m.Features[1].ScopeNotes.Select(n => (n.Label, n.Reason)));
        Assert.Equal([("M:N.A.Renamed", "entryNoHit")], m.Features[2].ScopeNotes.Select(n => (n.Label, n.Reason)));
        Assert.Equal(1, m.Features[2].Functions);
    }

    [Fact]
    public void Scope_edit_warns_about_a_lost_entry_point()
    {
        var f = F("F2611_001", [], null, [Entry("M:N.A.Renamed", "src/Core/a.cs")]);
        var (_, res) = Apply(f, Inc("src/Ui/"));
        Assert.Contains(res.Warnings, w => w.Contains("入口が解析に当たりません") && w.Contains("M:N.A.Renamed"));
    }

    // ---- H: 取り込んだ機能に含まれる候補 ----
    [Fact]
    public void A_candidate_mostly_inside_an_existing_feature_is_marked_covered_but_an_accepted_or_small_overlap_is_not()
    {
        var g = G(Fn("A", "X", "src/Core/a.cs"), Fn("A", "Y", "src/Core/a.cs"), Fn("B", "Z", "src/Ui/b.cs"), Fn("B", "W", "src/Other/b2.cs"));
        var cands = FeatureCandidates.Propose(g);
        var d = TmpCopy.Ledger("traceloop-covered-");
        var s = new LedgerSession(d, FixtureClock.Nov2026, userName: () => "tester");
        ImportOps.Apply(s, ImportText("format: \"traceloop-import/1\"\nroot: \"app\"\nfeatures:\n  - key: \"core\"\n    name: \"コア\"\n    files: [\"src/Core/\", \"src/Ui/\"]\n"), "x.yml");
        var cov = FeatureOps.CoveredCandidates(LedgerStore.Load(d), g, cands);
        var fid = LedgerStore.Load(d).Features.Values.First(f => f.ImportKey == "core").Id;
        Assert.Equal(fid, cov["T:N.A"].Feature);                    // 2/2 が含まれる
        Assert.Equal(1.0, cov["T:N.A"].Ratio);
        Assert.DoesNotContain("T:N.B", cov.Keys);                   // 1/2（50%）は大半ではない
        // 確定済みの候補は対象にしない
        var acc = FeatureOps.Accept(s, "確定", null, [FeatureOps.DraftOf(cands.First(c => c.Key == "T:N.A"), "app")]);
        Assert.DoesNotContain("T:N.A", FeatureOps.CoveredCandidates(LedgerStore.Load(d), g, cands).Keys);
        Assert.NotNull(acc);
    }
}

