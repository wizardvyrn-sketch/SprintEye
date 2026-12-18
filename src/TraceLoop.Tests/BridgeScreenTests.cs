using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Analyzers.CSharp;
using TraceLoop.Bridge;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

/// <summary>
/// 0.80A: 変更要求の画面の「振り分け」タブの要求（<c>screen.list</c>・<c>screen.decide</c>・<c>impact.run</c>）を、設計検討の「状態 × 場合」の表
/// （docs/review/triage-screen-design-2026-12-14.md §3）どおりに確かめる。CLI（trace impact --cr / trace screen）と同じ Core を通る。
/// </summary>
public class BridgeScreenTests
{
    sealed class Rig : IDisposable
    {
        public readonly string Dir; readonly string _logs; public readonly TraceLog Log; public readonly TraceLoop.Bridge.Bridge B; readonly List<JsonObject> _out = [];
        int _n;
        public Rig(bool analysis = true)
        {
            Dir = TmpCopy.Ledger("traceloop-scr-");
            _logs = Path.Combine(Path.GetTempPath(), "traceloop-scrlog-" + Guid.NewGuid().ToString("N")[..8]);
            Log = new TraceLog(_logs, TimeProvider.System, LogSource.App);
            B = new TraceLoop.Bridge.Bridge(s => { lock (_out) _out.Add(JsonNode.Parse(s)!.AsObject()); return Task.CompletedTask; }, Log, app: "test");
            AppHandlers.Register(B, Dir, FixtureClock.Nov2026, log: Log, user: "tester");
            if (analysis) new LedgerIndex(Dir).StoreAnalysis(CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1"), []), DateTimeOffset.Now, 1);
            B.HandleAsync(JsonSerializer.Serialize(new { id = "h", type = "hello", payload = new { contract = Contract.Version } })).Wait();
        }
        public LedgerSession Session() => new(Dir, FixtureClock.Nov2026, userName: () => "tester");
        public JsonObject Call(string type, object payload)
        {
            var id = "r" + ++_n;
            B.HandleAsync(JsonSerializer.Serialize(new { id, type, payload })).Wait();
            lock (_out) return _out.Last(m => m["id"]?.GetValue<string>() == id);
        }
        public JsonNode Ok(string type, object payload) { var m = Call(type, payload); return m["ok"]!.GetValue<bool>() ? m["result"]! : throw new Xunit.Sdk.XunitException($"{type}: {m["error"]}"); }
        public string Err(string type, object payload) { var m = Call(type, payload); Assert.False(m["ok"]!.GetValue<bool>(), $"{type} should fail"); return m["error"]!["code"]!.GetValue<string>() + " " + m["error"]!["message"]!.GetValue<string>(); }
        /// <summary>trace impact --cr &lt;C&gt; -k memo と同じ道で、新しい変更要求に最初の洗い出しを記録する（起点の語 memo が変更要求に写る）。</summary>
        public string NewCrWithRun(string title = "メモの検索を直す")
        {
            var s = Session();
            var cr = LedgerOps.RegisterChangeRequest(s, title).Id;
            var index = new LedgerIndex(Dir);
            var graph = index.LoadGraph("app")!;
            var start = ImpactRunner.ResolveStarts(LedgerStore.Load(Dir), graph, new ImpactStart(["memo"], [], []), [], cr, out _);
            var res = ImpactEngine.Rank(graph, start);
            ImpactRunner.Record(s, index, cr, index.GetAnalysisState("app")!, graph, start, res, "app", [], null, new ImpactRunOptions(NoCochange: true), DateTimeOffset.Now);
            return cr;
        }
        public string LogText() => string.Join("\n", Directory.Exists(_logs) ? Directory.EnumerateFiles(_logs, "*.jsonl").SelectMany(f => TraceLog.ReadLinesShared(f)) : []);
        public void Dispose() { TmpCopy.Rm(Dir); TmpCopy.Rm(_logs); }
    }

    static JsonNode Row(JsonNode list, int rank) => list["candidates"]!.AsArray().First(c => c!["rank"]!.GetValue<int>() == rank)!;
    static string? S(JsonNode n, string key) => n[key]?.GetValue<string>();

    [Fact]
    public void Open_change_request_without_runs_says_no_runs_and_without_starts_points_to_the_cli()
    {
        using var t = new Rig();
        var cr = LedgerOps.RegisterChangeRequest(t.Session(), "まだ洗い出していない").Id;
        var l = t.Ok("screen.list", new { cr });
        Assert.Equal("no_runs", S(l, "problem"));
        Assert.False(l["canRun"]!.GetValue<bool>());
        Assert.Equal($"trace impact --cr {cr} -k <語>", S(l, "hint"));
        Assert.Empty(l["candidates"]!.AsArray());
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr }));               // 起点が無いので画面からは始められない
        Assert.StartsWith("E_NOT_FOUND", t.Err("screen.list", new { cr = "C2699_999" }));
    }

    [Fact]
    public void Candidates_are_listed_and_decided_in_one_transaction_with_numbering_and_replacement()
    {
        using var t = new Rig();
        var cr = t.NewCrWithRun();
        var l = t.Ok("screen.list", new { cr });
        Assert.Null(l["problem"]);
        Assert.Equal(1, l["run"]!.GetValue<long>());
        Assert.Equal(3, l["budget"]!.GetValue<int>());
        Assert.Equal(0, l["decided"]!.GetValue<int>());
        Assert.True(l["canRun"]!.GetValue<bool>());
        Assert.Equal("良好", S(l, "level"));
        var all = l["candidates"]!.AsArray();
        Assert.Equal(3, all.Count(c => c!["inBudget"]!.GetValue<bool>()));
        Assert.True(all.Count > 3);                                                          // 予算の外も保存分は返す（画面の「もっと見る」）
        Assert.All(all, c => Assert.Null(c!["decision"]));

        // 対象外は理由が必須（契約でも断る）
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 1 }, decision = "対象外" }));
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.decide", new { cr, run = 1, ranks = Array.Empty<int>(), decision = "要調査" }));
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 1 }, decision = "たぶん" }));
        Assert.StartsWith("E_NOT_FOUND", t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 999 }, decision = "要調査" }));
        // 複数を 1 回で対象 → 連番
        var d = t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 1, 2 }, decision = "対象", summary = "秘密の要約" });
        Assert.Equal([$"{cr}-01", $"{cr}-02"], d["outcomes"]!.AsArray().Select(o => S(o!, "item")!).ToArray());
        // 要調査 → 決め直して対象外（置き換え）
        t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 3 }, decision = "要調査" });
        var re = t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 3 }, decision = "対象外", reason = "秘密の理由" });
        Assert.True(re["outcomes"]![0]!["replaced"]!.GetValue<bool>());
        // 附番済みを含む選択は全体を断る（ほかの候補も変わらない）
        var before = File.ReadAllText(Path.Combine(t.Dir, "changes", cr + ".yml"));
        var refused = t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 4, 1 }, decision = "要調査" });
        Assert.Contains($"{cr}-01", refused);
        Assert.Equal(before, File.ReadAllText(Path.Combine(t.Dir, "changes", cr + ".yml")));

        var after = t.Ok("screen.list", new { cr });
        Assert.Equal(3, after["decided"]!.GetValue<int>());
        Assert.Equal("対象", S(Row(after, 1), "decision"));
        Assert.Equal($"{cr}-01", S(Row(after, 1), "item"));
        Assert.Equal("秘密の理由", S(Row(after, 3), "reason"));
        // 附番したアイテムは変更要求の一覧（「開発アイテム」タブ）にも出る
        var crs = t.Ok("cr.list", new { });
        var mine = crs["items"]!.AsArray().First(c => S(c!, "id") == cr)!;
        Assert.Equal(2, mine["items"]!.AsArray().Count);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.Contains("screen", log);
        foreach (var secret in new[] { "秘密の要約", "秘密の理由", "MemoService" }) Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public void Rerun_uses_the_recorded_starts_gives_a_new_run_with_open_decisions_and_marks_the_previous_ones()
    {
        using var t = new Rig();
        var cr = t.NewCrWithRun();
        t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 1 }, decision = "対象" });
        t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 2 }, decision = "対象外", reason = "表示だけ" });
        var r = t.Ok("impact.run", new { cr });
        Assert.Equal(2, r["run"]!.GetValue<long>());
        // 画面が古い実行を見たまま決めようとしたら断る（新しい実行がある旨）。台帳は変わらない
        var stale = t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 3 }, decision = "要調査" });
        Assert.StartsWith("E_BAD_REQUEST", stale);
        Assert.Contains("実行 2", stale);
        Assert.Equal(3, r["budget"]!.GetValue<int>());
        Assert.False(string.IsNullOrEmpty(S(r, "cochange")));                                // 共変更を使ったかどうかを黙らない
        var l = t.Ok("screen.list", new { cr });
        Assert.Equal(2, l["run"]!.GetValue<long>());
        Assert.Equal(2, l["runs"]!.GetValue<int>());
        Assert.Equal(0, l["decided"]!.GetValue<int>());                                     // 決定は引き継がない
        Assert.Equal("対象", S(Row(l, 1), "prev"));
        Assert.Equal($"{cr}-01", S(Row(l, 1), "prevItem"));
        Assert.Equal(1, Row(l, 1)["prevRun"]!.GetValue<long>());
        Assert.Equal("対象外", S(Row(l, 2), "prev"));
        Assert.Null(Row(l, 3)["prev"]);
        // 同じ起点・同じ解析なので候補の並びは同じ（CLI の記録と画面のやり直しが同じ計算）
        var runs = LedgerStore.Load(t.Dir).ChangeRequests[cr].AnalysisRuns;
        Assert.Equal(runs[0].Result.Digest, runs[1].Result.Digest);
        Assert.Equal("memo", LedgerStore.Load(t.Dir).ChangeRequests[cr].Starts[0].Keyword);
    }

    [Fact]
    public void Expired_candidates_closed_change_requests_and_missing_analysis_are_reported_with_reasons()
    {
        using var t = new Rig();
        var cr = t.NewCrWithRun();
        // 候補が索引から消えた（古くなって削除された）
        new LedgerIndex(t.Dir).StoreCandidates(cr, 1, [], DateTimeOffset.Now);
        var ex = t.Ok("screen.list", new { cr });
        Assert.Equal("expired", S(ex, "problem"));
        Assert.True(ex["canRun"]!.GetValue<bool>());
        Assert.StartsWith("E_NOT_FOUND", t.Err("screen.decide", new { cr, run = 1, ranks = new[] { 1 }, decision = "要調査" }));
        t.Ok("impact.run", new { cr });
        Assert.Null(S(t.Ok("screen.list", new { cr }), "problem"));
        // 中止した変更要求は読むだけ
        CrOps.Cancel(t.Session(), cr, "不要になった");
        var closed = t.Ok("screen.list", new { cr });
        Assert.True(closed["closed"]!.GetValue<bool>());
        Assert.False(closed["canRun"]!.GetValue<bool>());
        Assert.NotEmpty(closed["candidates"]!.AsArray());
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.decide", new { cr, run = 2, ranks = new[] { 1 }, decision = "要調査" }));
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr }));
        // 見本の C2611_001 の起点（F2611_001）は見本のソースに当たらない → 理由つきで断る
        Assert.Contains("範囲", t.Err("impact.run", new { cr = "C2611_001" }));
    }

    [Fact]
    public void Rerun_without_an_analysis_is_refused_and_says_to_scan()
    {
        using var t = new Rig(analysis: false);
        var e = t.Err("impact.run", new { cr = "C2611_001" });
        Assert.StartsWith("E_NOT_FOUND", e);
        Assert.Contains("scan --reverse", e);
        // 古い実行（見本の実行 1）の候補は索引に無い
        Assert.Equal("expired", S(t.Ok("screen.list", new { cr = "C2611_001" }), "problem"));
        Assert.StartsWith("E_NOT_FOUND", t.Err("impact.hits", new { words = new[] { "memo" }, features = Array.Empty<string>() }));
        Assert.StartsWith("E_NOT_FOUND", t.Err("impact.suggest", new { text = "メモの検索 memo search" }));
    }

    // ---- 0.81A: 起点の指定・取り消し（docs/review/triage-starts-undo-design-2026-12-15.md §3）----

    static object[] Kw(params string[] words) => [.. words.Select(w => new { kind = "キーワード", value = w, label = w })];

    [Fact]
    public void Hits_and_suggestions_show_how_the_draft_starts_match_without_writing()
    {
        using var t = new Rig();
        var before = Directory.GetFiles(Path.Combine(t.Dir, "changes")).Select(File.ReadAllText).ToList();
        var h = t.Ok("impact.hits", new { words = new[] { "memo", " memo ", "zzzqqq", "" }, features = new[] { "F2611_001" } });
        var words = h["words"]!.AsArray();
        Assert.Equal(2, words.Count);                                                        // 空白は除き、重なりは 1 つに
        Assert.True(words[0]!["total"]!.GetValue<int>() > 0);
        Assert.Equal(0, words[1]!["total"]!.GetValue<int>());
        Assert.Equal(0, h["features"]![0]!["functions"]!.GetValue<int>());                   // 見本の機能は見本のソースに当たらない（0 と示す）
        Assert.Equal("再開カードの表示", S(h["features"]![0]!, "name"));
        Assert.Equal(25, h["tooBroadAt"]!.GetValue<int>());
        Assert.StartsWith("E_NOT_FOUND", t.Err("impact.hits", new { words = Array.Empty<string>(), features = new[] { "F2699_999" } }));
        var sg = t.Ok("impact.suggest", new { text = "メモの検索で memo の search を直す" });
        Assert.Contains(sg["words"]!.AsArray(), w => S(w!, "word") == "memo");
        Assert.True(sg["candidates"]!.GetValue<int>() >= 2);
        Assert.Equal(before, Directory.GetFiles(Path.Combine(t.Dir, "changes")).Select(File.ReadAllText).ToList());
    }

    [Fact]
    public void Run_with_given_starts_records_the_first_run_replaces_the_starts_and_refuses_bad_starts_without_writing()
    {
        using var t = new Rig();
        var cr = LedgerOps.RegisterChangeRequest(t.Session(), "起点を画面で選ぶ").Id;
        // 起点の無い起票の変更要求も、画面から最初の洗い出しができる
        var r1 = t.Ok("impact.run", new { cr, starts = Kw("memo") });
        Assert.Equal(1, r1["run"]!.GetValue<long>());
        var l = t.Ok("screen.list", new { cr });
        Assert.Equal("memo", S(l["starts"]![0]!, "value"));
        Assert.Equal("キーワード", S(l["starts"]![0]!, "kind"));
        Assert.True(l["canRun"]!.GetValue<bool>());
        Assert.Null(S(l, "hint"));
        var file = Path.Combine(t.Dir, "changes", cr + ".yml");
        var before = File.ReadAllText(file);
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr, starts = Kw("m") }));                 // 1 文字の語
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr, starts = Array.Empty<object>() }));    // 起点 0 件
        Assert.StartsWith("E_NOT_FOUND", t.Err("impact.run", new { cr, starts = new[] { new { kind = "機能", value = "F2699_999", label = "" } } }));
        Assert.Contains("範囲", t.Err("impact.run", new { cr, starts = new[] { new { kind = "機能", value = "F2611_001", label = "" } } }));
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr, starts = new[] { new { kind = "関数", value = "M:MiniApp.Core.MemoService.Add(System.String)", label = "" } } }));
        Assert.StartsWith("E_NOT_FOUND", t.Err("impact.run", new { cr, starts = Kw("zzzqqq") }));             // どれにも合わない
        Assert.StartsWith("E_BAD_REQUEST", t.Err("impact.run", new { cr, starts = new[] { new { kind = "ほか", value = "x", label = "" } } }));
        Assert.Equal(before, File.ReadAllText(file));                                                         // 断ったときは何も書かない
        // 違う起点 → 置き換え・履歴。同じ起点 → 履歴を足さない
        Assert.Equal(2, t.Ok("impact.run", new { cr, starts = Kw("memo", "search", "MEMO") })["run"]!.GetValue<long>());
        var c2 = LedgerStore.Load(t.Dir).ChangeRequests[cr];
        Assert.Equal(["memo", "search"], c2.Starts.Select(x => x.Keyword!).ToArray());                        // 大文字小文字の重なりは 1 つに
        Assert.Equal("キーワード memo、キーワード search", Assert.Single(c2.History, x => x.Field == "starts").To);
        t.Ok("impact.run", new { cr, starts = Kw("memo", "search") });
        t.Ok("impact.run", new { cr });                                                                       // 記録した起点でやり直す
        var c4 = LedgerStore.Load(t.Dir).ChangeRequests[cr];
        Assert.Equal(4, c4.AnalysisRuns.Count);
        Assert.Single(c4.History, x => x.Field == "starts");
        Assert.Equal(4, t.Ok("screen.list", new { cr })["run"]!.GetValue<long>());
        // 見本の C2611_001（起点 F2611_001 は見本のソースに当たらない）も、語を指定すれば洗い出せ、以後のやり直しも通る
        t.Ok("impact.run", new { cr = "C2611_001", starts = Kw("memo") });
        Assert.Equal(3, t.Ok("impact.run", new { cr = "C2611_001" })["run"]!.GetValue<long>());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.DoesNotContain("zzzqqq", log);
        Assert.DoesNotContain("search", log);
    }

    [Fact]
    public void Undo_returns_decisions_to_open_and_refuses_numbered_open_stale_or_closed_ones()
    {
        using var t = new Rig();
        var cr = t.NewCrWithRun();
        t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 1 }, decision = "対象" });
        t.Ok("screen.decide", new { cr, run = 1, ranks = new[] { 2, 3 }, decision = "要調査" });
        Assert.Contains($"{cr}-01", t.Err("screen.undo", new { cr, run = 1, ranks = new[] { 2, 1 } }));
        Assert.Contains("未決", t.Err("screen.undo", new { cr, run = 1, ranks = new[] { 2, 4 } }));
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.undo", new { cr, run = 1, ranks = Array.Empty<int>() }));
        Assert.Equal(3, t.Ok("screen.list", new { cr })["decided"]!.GetValue<int>());
        Assert.Equal(2, t.Ok("screen.undo", new { cr, run = 1, ranks = new[] { 2, 3 } })["count"]!.GetValue<int>());
        var l = t.Ok("screen.list", new { cr });
        Assert.Equal(1, l["decided"]!.GetValue<int>());
        Assert.Null(Row(l, 2)["decision"]);
        t.Ok("impact.run", new { cr });
        Assert.Contains("実行 2", t.Err("screen.undo", new { cr, run = 1, ranks = new[] { 1 } }));            // 古い実行は断る
        CrOps.Cancel(t.Session(), cr, "やめた");
        Assert.StartsWith("E_BAD_REQUEST", t.Err("screen.undo", new { cr, run = 2, ranks = new[] { 1 } }));
    }
}
