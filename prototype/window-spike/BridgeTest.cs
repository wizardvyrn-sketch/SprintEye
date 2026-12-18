using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindowSpike;

/// <summary>
/// 契約 v1 の headless テスト(窓なし。Linux の CI でもそのまま動く形)。Bridge に偽の送信先をつないで、
/// 例外・中断・時間切れ・版・並行の規則を確かめる(R-09)。終了コード 0=全部合格。
/// </summary>
public static class BridgeTest
{
    public sealed record TypedRequest { public required string Name { get; init; } public int? Count { get; init; } }
    public sealed record TypedResult { public required string Greeting { get; init; } }
    public sealed record WaitRequest { public int Ms { get; init; } = 300; }

    private sealed class Rig
    {
        public readonly List<JsonObject> Out = new(); public readonly List<string> Log = new(); public readonly Bridge B;
        public int Reads, MaxReads, Writes, MaxWrites;
        public volatile bool WaitCtSeen;
        public Rig(bool requireHello = true)
        {
            B = new Bridge(s => { lock (Out) Out.Add(JsonNode.Parse(s)!.AsObject()); return Task.CompletedTask; }, l => { lock (Log) Log.Add(l); }, app: "test", requireHello: requireHello);
            LegacyHandlers.Register(B);
            B.Register<Empty, object>("echo", Kind.Query, (_, _) => Task.FromResult<object>(new { ok = 1 }));
            B.Register<TypedRequest, TypedResult>("typed", Kind.Query, (_, p) => Task.FromResult(new TypedResult { Greeting = "hi " + p.Name }));
            B.Register<Empty, object>("boom", Kind.Query, (_, _) => throw new InvalidOperationException("SECRET-CONTENT-IN-EXCEPTION"));
            B.Register<Empty, object>("busy", Kind.Command, (_, _) => throw new BridgeException(Codes.LedgerBusy, "ledger is locked", new { holder = new { host = "PC1", sinceSec = 12 } }));
            B.Register<Empty, object>("conflict", Kind.Command, (_, _) => throw new BridgeException(Codes.Conflict, "changed since read", new { changed = new[] { "C2611_001", "F2611_002" } }));
            B.Register<WaitRequest, object>("commit", Kind.Command, async (ctx, p) => { ctx.PassCommitPoint(); await Task.Delay(p.Ms); return new { written = 1 }; });
            B.Register<WaitRequest, object>("write", Kind.Command, async (ctx, p) =>
            {
                var n = Interlocked.Increment(ref Writes); lock (this) MaxWrites = Math.Max(MaxWrites, n);
                try { await Task.Delay(p.Ms, ctx.Ct); } finally { Interlocked.Decrement(ref Writes); }
                return new { };
            });
            B.Register<WaitRequest, object>("read", Kind.Query, async (ctx, p) =>
            {
                var n = Interlocked.Increment(ref Reads); lock (this) MaxReads = Math.Max(MaxReads, n);
                try { await Task.Delay(p.Ms, ctx.Ct); } finally { Interlocked.Decrement(ref Reads); }
                return new { };
            });
            B.Register<WaitRequest, object>("hang", Kind.Query, async (ctx, _) => { try { await Task.Delay(Timeout.Infinite, ctx.Ct); } catch (OperationCanceledException) { WaitCtSeen = true; throw; } return new { }; });
            B.Register<Empty, object>("huge", Kind.Query, (_, _) => Task.FromResult<object>(new { blob = new string('x', Contract.MaxMessageBytes + 10) }));
        }
        public Task Send(object req) => B.HandleAsync(req is string s ? s : JsonSerializer.Serialize(req));
        public Task Call(string id, string type, object? payload = null, int? deadlineMs = null) => Send(deadlineMs is null ? new { id, type, payload } : (object)new { id, type, payload, deadlineMs });
        public JsonObject[] For(string id) { lock (Out) return Out.Where(m => m["id"]?.GetValue<string>() == id).ToArray(); }
        public JsonObject? Resp(string id) => For(id).FirstOrDefault(m => m["ok"] is not null);
        public string? Code(string id) => Resp(id)?["error"]?["code"]?.GetValue<string>();
        public async Task Hello(string contract = Contract.Version) => await Call("hello" + Guid.NewGuid().ToString("N")[..4], "hello", new { contract, ui = "test" });
        public async Task<bool> Until(Func<bool> f, int ms = 3000) { var sw = System.Diagnostics.Stopwatch.StartNew(); while (!f()) { if (sw.ElapsedMilliseconds > ms) return false; await Task.Delay(5); } return true; }
    }


    /// <summary>
    /// 適合の記録(R-09): 本物の C# の Bridge が出した JSON を場面ごとに記録し、画面側のクライアント(ui/src/client.ts)が
    /// それをそのまま読めることを Node で確かめる(ui/test/client.test.ts)。型は C# から生成しているが、実際の線の上の JSON で確かめる。
    /// 形: [{ name, script: [{ when: "send:<id>", emit: [メッセージ...] }] }]。クライアントが <id> の要求を送ったら emit を順に返す。
    /// </summary>
    public static async Task<int> TranscriptAsync(string path)
    {
        var all = new JsonArray();
        async Task<JsonObject> Scene(string name, bool hello, Func<Rig, Func<string, int, Task<JsonArray>>, Task> body)
        {
            var r = new Rig(hello); var script = new JsonArray(); var seen = 0;
            async Task<JsonArray> Capture(string when, int settleMs = 60)
            {
                await Task.Delay(settleMs);
                JsonObject[] snap; lock (r.Out) snap = r.Out.Skip(seen).ToArray(); seen += snap.Length;
                var emit = new JsonArray(); foreach (var m in snap) emit.Add(m.DeepClone());
                script.Add(new JsonObject { ["when"] = "send:" + when, ["emit"] = emit });
                return emit;
            }
            await body(r, (id, settle) => Capture(id, settle));
            return new JsonObject { ["name"] = name, ["script"] = script };
        }
        all.Add(await Scene("hello", true, async (r, cap) => { await r.Call("1", "hello", new { contract = "1.0", ui = "test" }); await cap("1", 60); }));
        all.Add(await Scene("typed-ok", false, async (r, cap) => { await r.Call("1", "typed", new { name = "A" }); await cap("1", 60); }));
        all.Add(await Scene("typed-invalid", false, async (r, cap) => { await r.Call("1", "typed", new { name = "A", extra = 1 }); await cap("1", 60); }));
        all.Add(await Scene("internal", false, async (r, cap) => { await r.Call("1", "boom"); await cap("1", 60); }));
        all.Add(await Scene("ledger-busy", false, async (r, cap) => { for (var i = 1; i <= 4; i++) { await r.Call(i.ToString(), "busy"); await cap(i.ToString(), 60); } }));
        all.Add(await Scene("conflict", false, async (r, cap) => { await r.Call("1", "conflict"); await cap("1", 60); }));
        all.Add(await Scene("job-cancel", false, async (r, cap) =>
        {
            var job = r.Call("1", "slow", new { steps = 100, stepMs = 15 }); await cap("1", 100);
            await r.Call("2", "cancel", new { target = "1" }); await job; await cap("2", 60);
        }));
        all.Add(await Scene("commit-no-cancel", false, async (r, cap) =>
        {
            var w = r.Call("1", "commit", new { ms = 200 }); await cap("1", 30);
            await r.Call("2", "cancel", new { target = "1" }); await w; await cap("2", 20);
        }));
        all.Add(await Scene("event", false, async (r, cap) => { await r.B.NotifyAsync("ledger.changed", new { ids = new[] { "F2611_001" } }); await cap("-", 60); }));
        File.WriteAllText(path, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new System.Text.UTF8Encoding(false));
        return 0;
    }

    /// <summary>gen-ts 用: 登録された要求の一覧(型の正本)。</summary>
    public static IReadOnlyDictionary<string, Bridge.Handler> HandlersForGen() => new Rig(false).B.Handlers;

    private static bool Throws(Action a) { try { a(); return false; } catch (InvalidOperationException) { return true; } }

    public static async Task<int> RunAsync(TextWriter o)
    {
        int ok = 0, ng = 0;
        void Check(string name, bool cond, string? detail = null) { if (cond) ok++; else ng++; o.WriteLine($"  {(cond ? "OK " : "NG ")} {name}{(cond || detail is null ? "" : "  → " + detail)}"); }

        o.WriteLine("hello・版");
        { var r = new Rig(); await r.Call("1", "echo"); Check("hello 前の要求は拒否", r.Code("1") == Codes.BadRequest); }
        { var r = new Rig(); await r.Call("h", "hello", new { contract = "1.0" }); var res = r.Resp("h")?["result"];
          Check("hello の応答に版・種類・上限", res?["contract"]?.GetValue<string>() == "1.0" && res["types"]!.AsArray().Count >= 5 && res["limits"]?["maxMessageBytes"]?.GetValue<int>() == Contract.MaxMessageBytes, res?.ToJsonString());
          await r.Call("2", "echo"); Check("hello 後は通る", r.Resp("2")?["ok"]?.GetValue<bool>() == true); }
        { var r = new Rig(); await r.Call("h", "hello", new { contract = "2.0" }); Check("major が違えば E_VERSION(server・client つき)", r.Code("h") == Codes.Version && r.Resp("h")!["error"]!["details"]!["server"]!.GetValue<string>() == "1.0"); }
        { var r = new Rig(); await r.Call("h", "hello", new { contract = "1.7" }); Check("minor が違っても通る(追加は互換)", r.Resp("h")?["ok"]?.GetValue<bool>() == true); }

        o.WriteLine("包みの不正・型");
        { var r = new Rig(false); await r.Send("not json"); Check("JSON でない → E_BAD_REQUEST(id なし)", r.Out.Count == 1 && r.Out[0]["error"]?["code"]?.GetValue<string>() == Codes.BadRequest);
          await r.Send("{\"type\":\"echo\"}"); Check("id なし → E_BAD_REQUEST", r.Out.Count == 2 && r.Out[1]["error"]?["code"]?.GetValue<string>() == Codes.BadRequest);
          await r.Send("{\"id\":\"x\"}"); Check("type なし → E_BAD_REQUEST", r.Code("x") == Codes.BadRequest);
          await r.Call("u", "nope"); Check("未知の type → E_UNKNOWN_TYPE", r.Code("u") == Codes.UnknownType);
          await r.Call("t1", "typed", new { name = "A" }); Check("型どおりの payload → 結果", r.Resp("t1")?["result"]?["greeting"]?.GetValue<string>() == "hi A");
          await r.Call("t2", "typed", new { name = "A", extra = 1 }); Check("未知のキー → E_INVALID_PAYLOAD", r.Code("t2") == Codes.InvalidPayload);
          await r.Call("t3", "typed", new { count = 1 }); Check("必須の欠け → E_INVALID_PAYLOAD", r.Code("t3") == Codes.InvalidPayload);
          await r.Call("t4", "typed", new { name = 5 }); Check("型の違い → E_INVALID_PAYLOAD(details.path)", r.Code("t4") == Codes.InvalidPayload && r.Resp("t4")!["error"]!["details"]?["path"] is not null);
          await r.Call("t5", "typed"); Check("payload なし → E_INVALID_PAYLOAD", r.Code("t5") == Codes.InvalidPayload); }

        o.WriteLine("想定外の例外(必ず 1 つ応答が返り、内容は漏れない)");
        { var r = new Rig(false); await r.Call("b", "boom");
          var m = r.Resp("b"); var text = m?.ToJsonString() ?? ""; string logs; lock (r.Log) logs = string.Join("\n", r.Log);
          Check("E_INTERNAL で応答が返る(Promise が待ち続けない)", r.Code("b") == Codes.Internal && r.For("b").Length == 1);
          Check("応答に例外のメッセージが出ない", !text.Contains("SECRET"), text);
          Check("ログにも例外のメッセージが出ない(型名と ref のみ)", !logs.Contains("SECRET") && logs.Contains("InvalidOperationException"), logs);
          Check("details.ref が応答とログで一致", logs.Contains(m!["error"]!["details"]!["ref"]!.GetValue<string>())); }

        o.WriteLine("台帳のエラー(R-04 の ledger_busy・conflict)");
        { var r = new Rig(false); await r.Call("1", "busy"); await r.Call("2", "conflict");
          var e1 = r.Resp("1")!["error"]!; var e2 = r.Resp("2")!["error"]!;
          Check("E_LEDGER_BUSY は retryable=true・保持者の情報つき", e1["code"]!.GetValue<string>() == Codes.LedgerBusy && e1["retryable"]!.GetValue<bool>() && e1["details"]!["holder"]!["host"]!.GetValue<string>() == "PC1");
          Check("E_CONFLICT は retryable=false・変わった ID の一覧つき", e2["code"]!.GetValue<string>() == Codes.Conflict && !e2["retryable"]!.GetValue<bool>() && e2["details"]!["changed"]!.AsArray().Count == 2); }

        o.WriteLine("中断・並行・時間切れ");
        { var r = new Rig(false);
          var job = r.Call("j1", "slow", new { steps = 50, stepMs = 20 });
          await r.Until(() => r.For("j1").Any(m => m["type"]?.GetValue<string>() == "progress"));
          await r.Call("j2", "slow", new { steps = 1 });
          Check("ジョブは同時に 1 つ(2 つ目は E_BUSY・実行中の情報つき)", r.Code("j2") == Codes.Busy && r.Resp("j2")!["error"]!["details"]!["running"]!["id"]!.GetValue<string>() == "j1");
          await r.Call("c1", "cancel", new { target = "j1" }); await job;
          Check("cancel の応答は cancelled=true", r.Resp("c1")!["result"]!["cancelled"]!.GetValue<bool>());
          Check("中断されたジョブは E_CANCELLED を返し、応答は 1 つだけ", r.Code("j1") == Codes.Cancelled && r.For("j1").Count(m => m["ok"] is not null) == 1);
          var prog = r.For("j1").Count(m => m["type"]?.GetValue<string>() == "progress");
          Check("進捗は件数だけ(phase・done・total)", r.For("j1").Where(m => m["type"]?.GetValue<string>() == "progress").All(m => m["payload"]!.AsObject().All(kv => kv.Key is "phase" or "done" or "total")), $"{prog} 件");
          await r.Call("j3", "slow", new { steps = 2 }); Check("終わったあとは次のジョブが通る", r.Resp("j3")?["ok"]?.GetValue<bool>() == true);
          await r.Call("c2", "cancel", new { target = "j1" }); Check("終わった要求の cancel は cancelled=false", !r.Resp("c2")!["result"]!["cancelled"]!.GetValue<bool>()); }
        { var r = new Rig(false);
          var w = r.Call("w", "commit", new { ms = 300 }); await Task.Delay(50);
          await r.Call("c", "cancel", new { target = "w" }); await w;
          Check("コミット点を過ぎた書き込みは cancel できない(cancelled=false, reason=committed)", !r.Resp("c")!["result"]!["cancelled"]!.GetValue<bool>() && r.Resp("c")!["result"]!["reason"]!.GetValue<string>() == "committed");
          Check("そして成功として返る(半端な状態を返さない)", r.Resp("w")?["ok"]?.GetValue<bool>() == true); }
        { var r = new Rig(false);
          var w = r.Call("w", "commit", new { ms = 300 }, deadlineMs: 50); await w;
          Check("コミット点を過ぎれば、時間切れでも成功として返る", r.Resp("w")?["ok"]?.GetValue<bool>() == true, r.Resp("w")?.ToJsonString()); }
        { var r = new Rig(false);
          await r.Call("h", "hang", new { }, deadlineMs: 100);
          Check("時間切れ → E_TIMEOUT(source=server)", r.Code("h") == Codes.Timeout && r.Resp("h")!["error"]!["details"]!["source"]!.GetValue<string>() == "server");
          Check("ハンドラの CancellationToken が取り消された", r.WaitCtSeen); }
        { var r = new Rig(false);
          await Task.WhenAll(Enumerable.Range(0, 6).Select(i => r.Call("w" + i, "write", new { ms = 40 })));
          Check("コマンドは 1 本ずつ(同時実行は最大 1)", r.MaxWrites == 1 && Enumerable.Range(0, 6).All(i => r.Resp("w" + i)?["ok"]?.GetValue<bool>() == true), $"max={r.MaxWrites}");
          await Task.WhenAll(Enumerable.Range(0, 6).Select(i => r.Call("r" + i, "read", new { ms = 60 })));
          Check("クエリは並行に走る(同時実行が 2 以上)", r.MaxReads >= 2, $"max={r.MaxReads}"); }
        { var r = new Rig(false);
          var a = r.Call("d", "hang", new { }); var b2 = r.Call("d", "echo"); await b2;
          Check("使用中の id は E_BAD_REQUEST(先の要求は影響を受けない)", r.Code("d") == Codes.BadRequest && r.For("d").Count(m => m["ok"] is not null) == 1);
          await r.Call("c", "cancel", new { target = "d" }); await a;
          Check("先の要求は cancel で終わり、応答は 1 つ", r.For("d").Count(m => m["ok"] is not null) == 2 && r.WaitCtSeen); }

        o.WriteLine("画面の読み込み直し(再 hello)・大きさ・通知");
        { var r = new Rig();
          await r.Hello(); var h = r.Call("old", "hang", new { }); await Task.Delay(30);
          await r.Hello(); await h;
          Check("再 hello で前のページの要求は中断され、返す先が無いので応答しない", r.WaitCtSeen && r.Resp("old") is null, $"ctSeen={r.WaitCtSeen} resp={r.Resp("old")?.ToJsonString()}"); }
        { var r = new Rig(false); await r.Call("h", "huge");
          Check("結果が上限超 → E_TOO_LARGE(details.bytes)", r.Code("h") == Codes.TooLarge && r.Resp("h")!["error"]!["details"]!["bytes"]!.GetValue<int>() > Contract.MaxMessageBytes); }
        { var r = new Rig(false); await r.B.NotifyAsync("ledger.changed", new { ids = new[] { "F2611_001" } });
          var m = r.Out[0]; Check("通知は type=event・name・payload を持ち、ok も id も持たない", m["type"]!.GetValue<string>() == "event" && m["name"]!.GetValue<string>() == "ledger.changed" && m["ok"] is null && m["id"] is null); }
        { var r = new Rig(false); await r.Call("x", "echo"); await r.Call("y", "boom");
          string[] lines; lock (r.Log) lines = r.Log.ToArray();
          var objs = lines.Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
          Check("ログは共通の項目(t・ev・lvl・src・run)と req を持つ", objs.All(o => o["t"] is not null && o["ev"] is not null && o["lvl"] is not null && o["src"] is not null && o["run"] is not null) && objs.Any(o => o["req"]?.GetValue<string>() == "x"));
          Check("ログのキーはイベントごとの閉じた一覧だけ(内容を入れる口がない)", objs.All(o => o.All(kv => LogLine.IsCommon(kv.Key) || LogLine.Allowed[o["ev"]!.GetValue<string>()].Contains(kv.Key))));
          Check("bridge と internal_error が同じ req で突き合わせられる", objs.Count(o => o["req"]?.GetValue<string>() == "y") == 2);
          Check("一覧にないキー・未知のイベントは書けない", Throws(() => LogLine.Make("bridge", "info", "z", ("payload", "SECRET"))) && Throws(() => LogLine.Make("nope", "info", null))); }

        o.WriteLine($"\n{ok} 件合格・{ng} 件失敗");
        return ng == 0 ? 0 : 1;
    }
}
