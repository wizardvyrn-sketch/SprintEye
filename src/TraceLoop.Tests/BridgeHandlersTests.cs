using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Analyzers.CSharp;
using TraceLoop.Bridge;
using TraceLoop.Core.Import;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

/// <summary>画面が呼ぶ要求（契約 v1 の登録）を、窓なしで確かめる。Core の操作を通るので CLI と同じ結果になる。</summary>
public class BridgeHandlersTests
{
    sealed class Rig : IDisposable
    {
        public readonly string Dir; public readonly List<JsonObject> Out = [];
        public readonly TraceLoop.Bridge.Bridge B; readonly string _logs; public readonly TraceLog Log;
        int _n;
        public Rig(bool analysis = true)
        {
            Dir = TmpCopy.Ledger("traceloop-br-");
            _logs = Path.Combine(Path.GetTempPath(), "traceloop-brlog-" + Guid.NewGuid().ToString("N")[..8]);
            Log = new TraceLog(_logs, TimeProvider.System, LogSource.App);
            B = new TraceLoop.Bridge.Bridge(s => { lock (Out) Out.Add(JsonNode.Parse(s)!.AsObject()); return Task.CompletedTask; }, Log, app: "test");
            AppHandlers.Register(B, Dir, FixtureClock.Nov2026, log: Log, user: "tester");
            if (analysis)
            {
                var r = CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1"), []);
                new LedgerIndex(Dir).StoreAnalysis(r, DateTimeOffset.Now, 1);
            }
        }
        public async Task Hello() => await B.HandleAsync(JsonSerializer.Serialize(new { id = "h", type = "hello", payload = new { contract = Contract.Version } }));
        public async Task<JsonObject> Call(string type, object? payload = null)
        {
            var id = "r" + ++_n;
            await B.HandleAsync(JsonSerializer.Serialize(new { id, type, payload = payload ?? new { } }));
            lock (Out) return Out.Last(m => m["id"]?.GetValue<string>() == id);
        }
        public static JsonNode R(JsonObject m) => m["ok"]!.GetValue<bool>() ? m["result"]! : throw new Xunit.Sdk.XunitException("error: " + m["error"]);
        public void Dispose() { TmpCopy.Rm(Dir); TmpCopy.Rm(_logs); }
        public string LogText() => string.Join("\n", Directory.Exists(_logs) ? Directory.EnumerateFiles(_logs, "*.jsonl").SelectMany(f => TraceLog.ReadLinesShared(f)) : []);
    }

    [Fact]
    public async Task App_info_summarises_the_ledger_and_the_analysis()
    {
        using var t = new Rig(); await t.Hello();
        var r = Rig.R(await t.Call("app.info"));
        Assert.Equal("FocusCoach", r["system"]!.GetValue<string>());
        Assert.Equal(2, r["counts"]!["features"]!.GetValue<int>());
        Assert.Equal("良好", r["roots"]![0]!["analysis"]!["level"]!.GetValue<string>());
    }

    [Fact]
    public async Task Feature_candidates_can_be_accepted_once_and_then_show_as_accepted()
    {
        using var t = new Rig(); await t.Hello();
        var c = Rig.R(await t.Call("features.candidates", new { }));
        Assert.Equal(5, c["total"]!.GetValue<int>());
        var keys = c["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).ToList();
        var acc = Rig.R(await t.Call("features.accept", new { keys = new[] { keys[0], keys[1] }, name = "メモの管理" }));
        Assert.Equal("F2611_003", acc["id"]!.GetValue<string>());
        var again = await t.Call("features.candidates", new { });
        Assert.Equal(2, Rig.R(again)["accepted"]!.GetValue<int>());
        Assert.Equal("F2611_003", Rig.R(again)["items"]![0]!["acceptedBy"]!.GetValue<string>());
        var dup = await t.Call("features.accept", new { keys = new[] { keys[0] }, name = "別名" });
        Assert.Equal("E_BAD_REQUEST", dup["error"]!["code"]!.GetValue<string>());           // すでに確定済み
        Assert.Contains("すでに", dup["error"]!["message"]!.GetValue<string>());
        var list = Rig.R(await t.Call("features.list"));
        Assert.Equal(3, list["items"]!.AsArray().Count);
        var ren = Rig.R(await t.Call("features.rename", new { id = "F2611_003", name = "メモ一覧" }));
        Assert.Equal("メモ一覧", ren["name"]!.GetValue<string>());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
    }

    [Fact]
    public async Task Without_an_analysis_the_candidates_say_so_with_not_found()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var m = await t.Call("features.candidates", new { });
        Assert.Equal("E_NOT_FOUND", m["error"]!["code"]!.GetValue<string>());
        Assert.Contains("scan --reverse", m["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Open_discussions_list_decide_link_and_wait_work_through_the_contract()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var l = Rig.R(await t.Call("qa.list"));
        Assert.Equal(53, l["items"]!.AsArray().Count);
        Assert.Equal(2, l["counts"]!["案提示・決定待ち"]!.GetValue<int>());
        var proposed = l["items"]!.AsArray().First(i => i!["status"]!.GetValue<string>() == "案提示・決定待ち")!;
        var id = proposed["id"]!.GetValue<string>();
        Assert.True(proposed["alternatives"]!.AsArray().Count >= 2);
        var bad = await t.Call("qa.decide", new { id, alt = "Z" });
        Assert.Equal("E_BAD_REQUEST", bad["error"]!["code"]!.GetValue<string>());
        Assert.Equal(id, Rig.R(await t.Call("qa.decide", new { id, alt = "A", by = "利用者代表", at = "2026-11-09" }))["id"]!.GetValue<string>());
        var after = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == id)!;
        Assert.Equal("決定", after["status"]!.GetValue<string>());
        Assert.Equal($"{id}-A", after["decision"]!["alternative"]!.GetValue<string>());
        var crs = Rig.R(await t.Call("cr.list"));
        Assert.Equal("C2611_001", crs["items"]![0]!["id"]!.GetValue<string>());
        Rig.R(await t.Call("qa.link", new { cr = "C2611_001", q = id }));
        var open = l["items"]!.AsArray().First(i => i!["status"]!.GetValue<string>() == "未回答" && i["id"]!.GetValue<string>() != "Q2611_002")!["id"]!.GetValue<string>();
        Rig.R(await t.Call("qa.wait", new { item = "C2611_001-03", q = open }));
        var blocked = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == open)!;
        Assert.Contains("C2611_001-03", blocked["blockingItems"]!.AsArray().Select(x => x!.GetValue<string>()));
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
    }

    [Fact]
    public async Task Handling_a_discussion_without_alternatives_works_through_the_contract_and_the_log_has_no_content()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var items = Rig.R(await t.Call("qa.list"))["items"]!.AsArray();
        var noAlt = items.Where(i => i!["status"]!.GetValue<string>() == "未回答" && i["alternatives"]!.AsArray().Count == 0).Select(i => i!["id"]!.GetValue<string>()).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.True(noAlt.Count >= 3);
        // 空の回答・理由なしの取り下げは契約のエラー（BAD_REQUEST）。台帳は変わらない
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.answer", new { id = noAlt[0], answer = "" }))["error"]!["code"]!.GetValue<string>());
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.withdraw", new { id = noAlt[0], reason = "" }))["error"]!["code"]!.GetValue<string>());
        Assert.Equal("E_INVALID_PAYLOAD", (await t.Call("qa.release", new { }))["error"]!["code"]!.GetValue<string>());   // 範囲の指定なしでは全部を解除しない
        // 追加回答なしで進める: 止めているアイテムの待ちも続けて解除する（画面の「待ちも解除する」と同じ呼び出し）
        Rig.R(await t.Call("qa.wait", new { item = "C2611_001-03", q = noAlt[0] }));
        Assert.Equal("回答済み（決定不要）", Rig.R(await t.Call("qa.proceed", new { id = noAlt[0], reason = "秘密の理由" }))["status"]!.GetValue<string>());
        Assert.Contains("C2611_001-03", Rig.R(await t.Call("qa.release", new { q = noAlt[0] }))["released"]!.AsArray().Select(x => x!.GetValue<string>()));
        var after = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == noAlt[0])!;
        Assert.Equal("追加回答なしで進める: 秘密の理由", after["statusNote"]!.GetValue<string>());
        Assert.Empty(after["blockingItems"]!.AsArray());
        // 回答・保留・取り下げ・案の追加
        Assert.Equal("回答済み（決定不要）", Rig.R(await t.Call("qa.answer", new { id = noAlt[1], answer = "秘密の回答", by = "利用者代表" }))["status"]!.GetValue<string>());
        Assert.Equal("保留", Rig.R(await t.Call("qa.defer", new { id = noAlt[2], reason = "来月", until = "2026-12-01" }))["status"]!.GetValue<string>());
        var deferred = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == noAlt[2])!;
        Assert.Equal(("来月", "2026-12-01"), (deferred["deferredReason"]!.GetValue<string>(), deferred["deferredUntil"]!.GetValue<string>()));
        var added = Rig.R(await t.Call("qa.alt_add", new { id = noAlt[2], summary = "秘密の案", pros = "良い" }));
        Assert.Equal(("A", $"{noAlt[2]}-A"), (added["letter"]!.GetValue<string>(), added["alt"]!.GetValue<string>()));
        Assert.Equal("取り下げ", Rig.R(await t.Call("qa.withdraw", new { id = noAlt[3 % noAlt.Count], reason = "秘密の取り下げ" }))["status"]!.GetValue<string>());
        // 取り下げた協議を再協議に戻す（個別リストは状態「取り下げ」の行）
        var wid = noAlt[3 % noAlt.Count];
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.reopen", new { id = wid, reason = "" }))["error"]!["code"]!.GetValue<string>());
        Assert.Equal("未回答", Rig.R(await t.Call("qa.reopen", new { id = wid, reason = "秘密の再協議の理由" }))["status"]!.GetValue<string>());
        var reopened = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == wid)!;
        Assert.Null(reopened["withdrawnReason"]);
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.Contains("\"type\":\"qa.proceed\"", log);
        Assert.DoesNotContain("秘密の再協議の理由", log);
        foreach (var secret in new[] { "秘密の理由", "秘密の回答", "秘密の案", "秘密の取り下げ" }) Assert.DoesNotContain(secret, log);
        Assert.Contains("qa_proceed", log);
    }

    [Fact]
    public async Task Sweep_run_returns_the_findings_through_the_contract_and_writes_nothing()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        string Digest() => string.Join("|", Directory.EnumerateFiles(t.Dir, "*.yml", SearchOption.AllDirectories).Order().Select(p => File.GetLastWriteTimeUtc(p).Ticks));
        var before = Digest();
        var r = Rig.R(await t.Call("sweep.run"));
        Assert.Equal(before, Digest());
        var f = r["findings"]!.AsArray();
        Assert.True(f.Count >= 8);
        Assert.Contains(f, x => x!["code"]!.GetValue<string>() == "S_PARENT_DONE" && x["subject"]!.GetValue<string>() == "Q2611_002");
        Assert.False(r["analysed"]!.GetValue<bool>());                       // 解析が無いので、ソースとの照合はしない
        Assert.Equal(f.Count, r["warnings"]!.GetValue<int>() + r["infos"]!.GetValue<int>());
        Assert.All(f, x => Assert.NotEqual("", x!["label"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Ripple_relate_and_add_work_through_the_contract_and_the_log_has_no_content()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        var open = Rig.R(await t.Call("ripple.get", new { id = "Q2611_002" }));
        Assert.Equal("open", open["direction"]!.GetValue<string>());
        Assert.Equal(["Q2611_001", "Q2611_005"], open["pairs"]!.AsArray().Select(x => x!["source"]!.GetValue<string>()).Order().ToArray());
        Assert.False(open["analysed"]!.GetValue<bool>());                                   // 解析が無い → 同じ機能だけ
        Assert.Equal("concluded", Rig.R(await t.Call("ripple.get", new { id = "Q2611_001" }))["direction"]!.GetValue<string>());
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.relate", new { id = "Q2611_002", to = "Q2611_001", kind = "でたらめ" }))["error"]!["code"]!.GetValue<string>());
        Assert.Equal("未回答", Rig.R(await t.Call("qa.relate", new { id = "Q2611_002", to = "Q2611_001", kind = "関係なし", note = "秘密のメモ" }))["status"]!.GetValue<string>());
        Assert.Equal("回答済み（決定不要）", Rig.R(await t.Call("qa.relate", new { id = "Q2611_002", to = "Q2611_005", kind = "付随解決" }))["status"]!.GetValue<string>());   // 付随解決は同じ要求で結論にもなる
        var item = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == "Q2611_002")!;
        Assert.Equal(["付随解決", "関係なし"], item["related"]!.AsArray().Select(x => x!["kind"]!.GetValue<string>()).Order().ToArray());
        var added = Rig.R(await t.Call("qa.add", new { title = "秘密の新しい協議", question = "秘密の質問", parent = "Q2611_001", refs = new[] { "F2611_001" } }));
        Assert.Equal("Q2611_054", added["id"]!.GetValue<string>());
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.add", new { title = "", parent = "Q2611_001" }))["error"]!["code"]!.GetValue<string>());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.Contains("qa_relate", log); Assert.Contains("qa_add", log);
        foreach (var secret in new[] { "秘密のメモ", "秘密の新しい協議", "秘密の質問" }) Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public async Task Reflect_and_a_changed_decision_work_through_the_contract()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        var qa = Path.Combine(TestSupport.RepoRoot(), "samples", "qa");
        QaOps.Import(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), QaProfile.Parse("fc", File.ReadAllText(Path.Combine(qa, "fc-qa.profile.yml"))), QaTableReader.Read(Path.Combine(qa, "FC_QA_sample.xlsx")), "FC_QA_sample.xlsx", QSourceKind.Excel);
        Rig.R(await t.Call("qa.decide", new { id = "Q2611_003", alt = "A" }));
        Rig.R(await t.Call("qa.link", new { cr = "C2611_001", q = "Q2611_003" }));
        Assert.Equal("E_BAD_REQUEST", (await t.Call("qa.reflect", new { id = "Q2611_001", cr = "C2611_999" }))["error"]!["code"]!.GetValue<string>());
        var r = Rig.R(await t.Call("qa.reflect", new { id = "Q2611_003", summary = "秘密のアイテム" }));
        Assert.Equal("C2611_001", r["cr"]!.GetValue<string>());
        var item = r["item"]!.GetValue<string>();
        var q = Rig.R(await t.Call("qa.list"))["items"]!.AsArray().First(i => i!["id"]!.GetValue<string>() == "Q2611_003")!;
        Assert.Equal([item], q["reflectedBy"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
        var d = Rig.R(await t.Call("qa.decide", new { id = "Q2611_003", alt = "B" }));
        Assert.Equal([item], d["repointed"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());     // 決め直すと、反映アイテムが付け替わる
        Assert.Empty(Rig.R(await t.Call("qa.decide", new { id = "Q2611_003", alt = "B" }))["repointed"]!.AsArray());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        Assert.DoesNotContain("秘密のアイテム", t.LogText());
    }

    [Fact]
    public async Task Unknown_types_and_bad_payloads_follow_the_contract_and_the_log_has_no_content()
    {
        using var t = new Rig(); await t.Hello();
        Assert.Equal("E_UNKNOWN_TYPE", (await t.Call("nope"))["error"]!["code"]!.GetValue<string>());
        Assert.Equal("E_INVALID_PAYLOAD", (await t.Call("features.accept", new { keys = new[] { "k" }, nam = "x" }))["error"]!["code"]!.GetValue<string>());   // 未知のキー・必須の欠け
        await t.Call("features.accept", new { keys = new[] { "T:N.Secret" }, name = "秘密の機能名" });
        var log = t.LogText();
        Assert.Contains("\"ev\":\"bridge\"", log);
        Assert.Contains("\"type\":\"features.accept\"", log);
        Assert.Contains("\"type\":\"unknown\"", log);                  // 登録に無い型は unknown（画面から来た文字列は書かない）
        Assert.DoesNotContain("秘密の機能名", log);
        Assert.DoesNotContain("nope", log);
    }

    [Fact]
    public async Task Generated_typescript_lists_every_registered_request_and_its_kind()
    {
        using var t = new Rig(analysis: false);
        var ts = TsGen.Generate(t.B.Handlers);
        foreach (var type in new[] { "app.info", "features.candidates", "features.accept", "features.list", "features.rename", "qa.list", "qa.decide", "qa.answer", "qa.proceed", "qa.defer", "qa.withdraw", "qa.reopen", "qa.alt_add", "qa.release", "qa.link", "qa.wait", "sweep.run", "ripple.get", "qa.relate", "qa.add", "qa.reflect", "cr.list", "item.apply", "cr.reopen", "cr.close", "cr.cancel", "screen.list", "screen.decide", "impact.run", "screen.undo", "impact.hits", "impact.suggest" })
            Assert.Contains($"\"{type}\"", ts);
        Assert.Contains("\"features.accept\": \"command\"", ts);
        Assert.Contains("\"qa.list\": \"query\"", ts);
        Assert.Contains("export interface QaItem", ts);
    }

    [Fact]
    public async Task Verify_check_and_apply_for_a_change_request_work_through_the_contract_and_the_log_has_no_names()
    {
        using var rig = new Rig();
        await rig.Hello();
        // 設定が無ければエラーにせず not_configured（画面は案内を出す）
        var r0 = Rig.R(await rig.Call("verify.check", new { cr = "C2611_001" }));
        Assert.Equal("not_configured", r0["problem"]!.GetValue<string>());
        // 変更箇所のアイテムの位置を見本のソース（csharp-mini）の関数にし、空の定義の索引で照合する
        var crFile = Path.Combine(rig.Dir, "changes", "C2611_001.yml");
        // 改行をそろえてから置き換える: Windows の取り出し（core.autocrlf）では見本が CRLF になり、2 行の置き換えが効かない
        File.WriteAllText(crFile, File.ReadAllText(crFile).Replace("\r\n", "\n")
            .Replace("file: \"src/FocusCoach.Core/ReturnPanel.cs\"", "file: \"src/MiniApp.Core/MemoService.cs\"")
            .Replace("kind: \"型\"\n      symbol: \"T:FocusCoach.Core.ReturnPanel\"", "kind: \"関数\"\n      symbol: \"M:MiniApp.Core.MemoService.Add(System.String)\""));
        var index = Path.Combine(rig.Dir, "..", Path.GetFileName(rig.Dir) + "-index.json");
        File.WriteAllText(index, """{ "format": "statescope-index/1", "terminals": [], "constraints": [], "agreements": [], "scenarios": [] }""");
        var src = Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1").Replace('\\', '/');
        File.WriteAllText(Path.Combine(rig.Dir, "local.yml"), $"roots:\n  app: \"{src}\"\nverify:\n  statescope:\n    index: \"{index.Replace('\\', '/')}\"\n");
        try
        {
            var r = Rig.R(await rig.Call("verify.check", new { cr = "C2611_001" }));
            Assert.Null(r["problem"]);
            Assert.Contains("MemoService.Add", r["units"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.Empty(r["plan"]!.AsArray());
            Assert.Empty(r["fallback"]!.AsArray());
            Assert.False(r["runsConfigured"]!.GetValue<bool>());
            Assert.Contains(r["findings"]!.AsArray(), f => f!["kind"]!.GetValue<string>() == "実行するシナリオなし");
            var proposals = r["proposals"]!.AsArray().Count;
            Assert.True(proposals >= 1);
            var a = Rig.R(await rig.Call("verify.apply", new { cr = "C2611_001" }));
            Assert.Equal(proposals, a["added"]!.AsArray().Count);
            Assert.Equal("追加テスト", a["added"]![0]!["kind"]!.GetValue<string>());
            var again = Rig.R(await rig.Call("verify.check", new { cr = "C2611_001" }));
            Assert.Empty(again["proposals"]!.AsArray());                               // 同じ要約のアイテムは足さない
            var list = Rig.R(await rig.Call("cr.list"));
            Assert.Contains(list["items"]![0]!["items"]!.AsArray(), i => i!["kind"]!.GetValue<string>() == "追加テスト");
            var missing = await rig.Call("verify.check", new { cr = "C2699_999" });
            Assert.Equal("E_NOT_FOUND", missing["error"]!["code"]!.GetValue<string>());
            var applyNone = await rig.Call("verify.apply", new { cr = "C2611_001" });
            Assert.True(applyNone["ok"]!.GetValue<bool>());                               // 足すものが無ければ 0 件
            Assert.Empty(Rig.R(applyNone)["added"]!.AsArray());
            // 0.90A: 端末のソースの場所が分からなければ、全シナリオと、そのコマンド・理由を渡す
            File.WriteAllText(index, "{ \"format\": \"statescope-index/1\", \"terminals\": [ { \"name\": \"srv\", \"adapter\": \"log\", \"launch\": { \"file\": \"python.exe\" }, \"elements\": [], \"states\": [], \"forbidden\": [], \"events\": [], \"dialogs\": [] } ], "
                + "\"constraints\": [], \"agreements\": [], \"scenarios\": [ { \"id\": \"one\", \"launch\": [], \"steps\": [] }, { \"id\": \"two\", \"launch\": [], \"steps\": [] } ] }");
            var u = Rig.R(await rig.Call("verify.check", new { cr = "C2611_001" }));
            Assert.Equal(["one", "two"], u["fallback"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.EndsWith("--scenario one,two", u["command"]!.GetValue<string>());
            Assert.Contains(u["findings"]!.AsArray(), f => f!["kind"]!.GetValue<string>() == "判断できない");
            Assert.Empty(u["proposals"]!.AsArray());
            var log = rig.LogText();
            Assert.Contains("verify.check", log);
            Assert.DoesNotContain("MemoService", log);
        }
        finally { File.Delete(index); }
    }

    [Fact]
    public async Task Item_apply_and_cr_reopen_follow_the_cli_rules_through_the_contract_and_the_log_has_no_reasons()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        static string Code(JsonObject m) => m["error"]!["code"]!.GetValue<string>();
        JsonArray Items() => Rig.R(t.Call("cr.list").Result)["items"]![0]!["items"]!.AsArray();
        string St(string id) => Items().First(i => i!["id"]!.GetValue<string>() == id)!["status"]!.GetValue<string>();
        // 1 件でもできないものがあれば全体を断る（01 実装済み・03 未着手 → 実機の確認は 03 ができない）
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "verify", ids = new[] { "C2611_001-01", "C2611_001-03" }, method = "実機" })));
        Assert.Equal("実装済み", St("C2611_001-01"));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "verify", ids = Array.Empty<string>(), method = "実機" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "delete", ids = new[] { "C2611_001-01" } })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "verify", ids = new[] { "C2611_001-01" }, method = "勘" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "status", ids = new[] { "C2611_001-01" }, to = "確認済み" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "status", ids = new[] { "C2611_001-01" }, to = "対象外" })));   // 理由なし
        // 整理なら未着手も確認済みに、実装済みは実機で
        Assert.Equal(1, Rig.R(await t.Call("item.apply", new { action = "verify", ids = new[] { "C2611_001-03" }, method = "整理", note = "秘密のメモ" }))["count"]!.GetValue<int>());
        Assert.Equal(1, Rig.R(await t.Call("item.apply", new { action = "verify", ids = new[] { "C2611_001-01" }, method = "実機" }))["count"]!.GetValue<int>());
        Assert.Equal(("確認済み", "整理"), (St("C2611_001-03"), Items().First(i => i!["id"]!.GetValue<string>() == "C2611_001-03")!["method"]!.GetValue<string>()));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "verify", ids = new[] { "C2611_001-01" }, method = "実機" })));   // 2 回目は断る
        Assert.Equal("確認済み", St("C2611_001-01"));
        Assert.Equal(1, Rig.R(await t.Call("item.apply", new { action = "status", ids = new[] { "C2611_001-01" }, to = "未着手" }))["count"]!.GetValue<int>());   // 戻すと確認の記録は消える
        Assert.Equal("未着手", St("C2611_001-01"));
        // 開き直し: 閉じていなければ断る。中止 → 理由なしは断る → 対応中。閉じている間はアイテムを変えられない
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.reopen", new { id = "C2611_001", reason = "x" })));
        CrOps.Cancel(new LedgerSession(t.Dir, FixtureClock.Nov2026, userName: () => "tester"), "C2611_001", "試験");
        Assert.Equal("中止", Rig.R(await t.Call("cr.list"))["items"]![0]!["status"]!.GetValue<string>());
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("item.apply", new { action = "status", ids = new[] { "C2611_001-01" }, to = "実装済み" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.reopen", new { id = "C2611_001", reason = " " })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.reopen", new { id = "C2699_999", reason = "x" })));
        Assert.True(Rig.R(await t.Call("cr.reopen", new { id = "C2611_001", reason = "秘密の開き直しの理由" }))["done"]!.GetValue<bool>());
        Assert.Equal("対応中", Rig.R(await t.Call("cr.list"))["items"]![0]!["status"]!.GetValue<string>());
        Assert.Equal(1, Rig.R(await t.Call("item.apply", new { action = "status", ids = new[] { "C2611_001-01" }, to = "実装済み" }))["count"]!.GetValue<int>());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.Contains("item.apply", log);
        Assert.Contains("cr.reopen", log);
        foreach (var secret in new[] { "秘密のメモ", "秘密の開き直しの理由" }) Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public async Task Cr_close_carry_force_and_cancel_follow_the_completion_check_through_the_contract()
    {
        using var t = new Rig(analysis: false); await t.Hello();
        static string Code(JsonObject m) => m["error"]!["code"]!.GetValue<string>();
        JsonNode Cr(string id) => Rig.R(t.Call("cr.list").Result)["items"]!.AsArray().First(c => c!["id"]!.GetValue<string>() == id)!;
        // 見本の C2611_001 はアイテムが 3 件とも終わっていない → 止めているものが出る。そのまま閉じるのは断る
        var blockers = Cr("C2611_001")["blockers"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        Assert.Contains(blockers, b => b.StartsWith("アイテム C2611_001-01", StringComparison.Ordinal));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "close" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "force", reason = " " })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "carry", carryTo = "" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "carry", carryTo = "C2611_001" })));   // 自分自身へは持ち越せない
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "later" })));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.cancel", new { id = "C2611_001", reason = "" })));
        Assert.Equal("対応中", Cr("C2611_001")["status"]!.GetValue<string>());
        // 新しい題名へ持ち越して閉じる: 変更要求が 1 件増え、元は完了（強制ではない）、移したアイテムは元で対象外
        var r = Rig.R(await t.Call("cr.close", new { id = "C2611_001", mode = "carry", carryTo = "秘密の持ち越し先" }));
        Assert.Equal(("完了", false), (r["status"]!.GetValue<string>(), r["forced"]!.GetValue<bool>()));
        var all = Rig.R(await t.Call("cr.list"))["items"]!.AsArray();
        Assert.Equal(2, all.Count);
        var target = all.First(c => c!["id"]!.GetValue<string>() != "C2611_001")!;
        Assert.Equal(3, target["items"]!.AsArray().Count);
        Assert.NotEmpty(target["blockers"]!.AsArray());
        var src = Cr("C2611_001");
        Assert.Empty(src["blockers"]!.AsArray());
        Assert.False(src["closedForced"]!.GetValue<bool>());
        Assert.StartsWith("持ち越し: " + target["id"]!.GetValue<string>(), src["closedNote"]!.GetValue<string>());
        Assert.All(src["items"]!.AsArray(), i => Assert.Equal("対象外", i!["status"]!.GetValue<string>()));
        Assert.Equal("E_BAD_REQUEST", Code(await t.Call("cr.close", new { id = "C2611_001", mode = "force", reason = "x" })));   // 2 回目は断る
        // 持ち越し先を強制して閉じる → 開き直す → 中止
        var tid = target["id"]!.GetValue<string>();
        Assert.True(Rig.R(await t.Call("cr.close", new { id = tid, mode = "force", reason = "秘密の強制の理由" }))["forced"]!.GetValue<bool>());
        Assert.True(Cr(tid)["closedForced"]!.GetValue<bool>());
        Rig.R(await t.Call("cr.reopen", new { id = tid, reason = "やり直し" }));
        Assert.Equal(("対応中", false), (Cr(tid)["status"]!.GetValue<string>(), Cr(tid)["closedForced"]!.GetValue<bool>()));
        Assert.True(Rig.R(await t.Call("cr.cancel", new { id = tid, reason = "秘密の中止の理由" }))["done"]!.GetValue<bool>());
        Assert.Equal("中止", Cr(tid)["status"]!.GetValue<string>());
        Assert.Empty(Cr(tid)["blockers"]!.AsArray());
        Assert.DoesNotContain(LedgerValidator.Check(LedgerStore.Load(t.Dir)), x => x.Severity == Severity.Error);
        var log = t.LogText();
        Assert.Contains("cr.close", log);
        Assert.Contains("cr.cancel", log);
        foreach (var secret in new[] { "秘密の持ち越し先", "秘密の強制の理由", "秘密の中止の理由" }) Assert.DoesNotContain(secret, log);
    }
}
