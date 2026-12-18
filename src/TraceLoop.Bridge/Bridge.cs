using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Core.Logging;

namespace TraceLoop.Bridge;

/// <summary>
/// 画面(JS)と C# の JSON 契約 v1(spec 05 §5.7)。窓の型(WPF/WebView2)に依存しない純粋な部分で、Linux の headless テストにもできる。
/// 要求  : {"id":"1","type":"x","payload":{...},"deadlineMs":5000}
/// 応答  : {"id":"1","ok":true,"result":{...}} / {"id":"1","ok":false,"error":{"code","message","retryable","details"?}}  — 要求ごとにちょうど 1 つ
/// 進捗  : {"type":"progress","id":"<要求の id>","payload":{phase,done,total?}}   (ok を持たない。件数だけ)
/// 通知  : {"type":"event","name":"...","payload":{...}}                        (ok も id も持たない。台帳の変更など)
/// 特別な要求: hello(最初。版の確認・前のページの要求の中断)、cancel(中断)
/// </summary>
public sealed class Bridge
{
    public sealed record Handler(Kind Kind, Type In, Type Out, Func<Ctx, JsonElement?, Task<object?>> Run);

    /// <summary>ハンドラに渡す文脈。中断のトークン・進捗・コミット点。</summary>
    public sealed class Ctx
    {
        private readonly Bridge _b; internal readonly Entry E;
        internal Ctx(Bridge b, Entry e) { _b = b; E = e; }
        public string Id => E.Id;
        public CancellationToken Ct => E.Cts.Token;
        public Task ProgressAsync(string phase, int done, int? total = null) =>
            _b.SendAsync(new JsonObject { ["type"] = "progress", ["id"] = E.Id, ["payload"] = JsonSerializer.SerializeToNode(new Progress { Phase = phase, Done = done, Total = total }, Contract.Strict) });
        /// <summary>これ以降は中断できない(台帳の書き込みのコミット点。03 章 §3.6.13)。cancel は「できなかった」と答える。</summary>
        public void PassCommitPoint() => E.Committed = true;
    }

    internal sealed class Entry(string id, string type, Kind kind, CancellationTokenSource cts)
    {
        public string Id { get; } = id; public string Type { get; } = type; public Kind Kind { get; } = kind;
        public CancellationTokenSource Cts { get; } = cts;
        public volatile bool Committed, TimedOut, CancelledByUser, Superseded;
    }

    private readonly Func<string, Task> _send;
    private readonly TraceLog _log;
    private readonly string _app, _ledgerSchema;
    private readonly bool _requireHello;
    // 台帳を切り替えるとき（はじめる）に、台帳に結び付いた要求を同じ種類で登録し直す。画面の読み取りと同時に起きうるので、スレッドセーフにする
    private readonly ConcurrentDictionary<string, Handler> _handlers = new();
    private readonly ConcurrentDictionary<string, Entry> _inflight = new();
    private readonly SemaphoreSlim _writer = new(1, 1);           // コマンドは 1 本ずつ(台帳の書き込みの直列化)
    private Entry? _runningJob; private readonly object _jobLock = new();
    private volatile bool _hello;

    public TaskCompletionSource<JsonNode?> SelfTestReport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Bridge(Func<string, Task> send, TraceLog? log = null, string app = "0.0", string ledgerSchema = "1", bool requireHello = true)
    { _send = send; _log = log ?? TraceLog.Off; _app = app; _ledgerSchema = ledgerSchema; _requireHello = requireHello; }

    // ---- 登録(ここが型の正本。gen-ts がここから TypeScript の型を作る) ----
    public IReadOnlyDictionary<string, Handler> Handlers => _handlers;
    public Bridge Register<TIn, TOut>(string type, Kind kind, Func<Ctx, TIn, Task<TOut>> run)
    {
        _handlers[type] = new Handler(kind, typeof(TIn), typeof(TOut), async (ctx, p) =>
        {
            TIn input;
            if (typeof(TIn) == typeof(Empty)) input = (TIn)(object)new Empty();
            else if (typeof(TIn) == typeof(JsonElement)) input = (TIn)(object)(p ?? JsonDocument.Parse("null").RootElement.Clone());   // 型を問わない(診断用)
            else
            {
                try { input = p is null ? throw new JsonException("payload required") : p.Value.Deserialize<TIn>(Contract.Strict)!; }
                catch (JsonException e) { throw new BridgeException(Codes.InvalidPayload, "payload does not match the contract", new { path = e.Path }); }
            }
            return await run(ctx, input);
        });
        return this;
    }

    public Task NotifyAsync(string name, object payload) =>
        SendAsync(new JsonObject { ["type"] = "event", ["name"] = name, ["payload"] = JsonSerializer.SerializeToNode(payload, Contract.Strict) });

    /// <summary>窓が閉じる・移動する: 実行中をすべて中断する。</summary>
    public void Shutdown() { foreach (var e in _inflight.Values) { e.Superseded = true; e.Cts.Cancel(); } }

    // ---- 要求の処理 ----
    public async Task HandleAsync(string requestJson)
    {
        string? id = null; Entry? entry = null; var sw = Stopwatch.StartNew(); string type = "?"; var outcome = "ok"; string? code = null;
        try
        {
            JsonObject req;
            try { req = JsonNode.Parse(requestJson)?.AsObject() ?? throw new BridgeException(Codes.BadRequest, "object expected"); }
            catch (JsonException) { throw new BridgeException(Codes.BadRequest, "invalid JSON"); }
            id = (req["id"] as JsonValue)?.TryGetValue<string>(out var s) == true ? s : throw new BridgeException(Codes.BadRequest, "id (string) required");
            type = (req["type"] as JsonValue)?.TryGetValue<string>(out var t) == true ? t : throw new BridgeException(Codes.BadRequest, "type (string) required");
            var payload = req["payload"] is { } pn ? JsonSerializer.Deserialize<JsonElement>(pn.ToJsonString()) : (JsonElement?)null;
            var deadline = (req["deadlineMs"] as JsonValue)?.TryGetValue<int>(out var d) == true ? d : (int?)null;

            JsonNode? result;
            if (type == "hello") result = Hello(payload);
            else if (type == "cancel") result = Cancel(payload);
            else
            {
                if (_requireHello && !_hello) throw new BridgeException(Codes.BadRequest, "hello required first");
                if (!_handlers.TryGetValue(type, out var h)) throw new BridgeException(Codes.UnknownType, $"unknown type: {type}");
                var ms = deadline ?? Contract.DefaultDeadlineMs(h.Kind);
                var cts = ms > 0 ? new CancellationTokenSource(ms) : new CancellationTokenSource();
                entry = new Entry(id, type, h.Kind, cts);
                if (!_inflight.TryAdd(id, entry)) throw new BridgeException(Codes.BadRequest, "id already in flight");
                cts.Token.Register(() => { if (!entry.CancelledByUser && !entry.Superseded) entry.TimedOut = true; });
                result = await RunAsync(h, entry, payload);
            }
            await SendAsync(new JsonObject { ["id"] = id, ["ok"] = true, ["result"] = result });
        }
        catch (Exception ex)
        {
            var (c, msg, details) = Map(ex, entry);
            code = c; outcome = "error";
            if (!(entry?.Superseded ?? false))   // 前のページの要求には返す先が無い
                await SendAsync(Error(id, c, msg, details));
        }
        finally
        {
            if (entry is not null) { _inflight.TryRemove(id!, out _); entry.Cts.Dispose(); }
            // ログには登録された要求の種類だけを書く（画面から来る未知の文字列はそのまま書かない。内容は決して書かない）
            var known = type is "hello" or "cancel" || _handlers.ContainsKey(type);
            var logKind = entry is null ? LogBridgeKind.None : entry.Kind switch { Kind.Query => LogBridgeKind.Query, Kind.Command => LogBridgeKind.Command, _ => LogBridgeKind.Job };
            LogCode? logCode = code is not null && LogCode.TryFrom(code, out var lc) ? lc : null;
            _log.Write(new BridgeEvent(logKind, known ? type : "unknown", outcome == "ok" ? LogOutcome.Ok : code == Codes.Cancelled ? LogOutcome.Cancelled : LogOutcome.Error, logCode, sw.ElapsedMilliseconds) { ReqOverride = SafeReq(id) });
        }
    }

    private async Task<JsonNode?> RunAsync(Handler h, Entry e, JsonElement? payload)
    {
        var ctx = new Ctx(this, e);
        bool gotJob = false, gotWriter = false;
        try
        {
            if (h.Kind == Kind.Job)
            {
                lock (_jobLock)
                {
                    if (_runningJob is { } r) throw new BridgeException(Codes.Busy, "another job is running", new { running = new { type = r.Type, id = r.Id } });
                    _runningJob = e; gotJob = true;
                }
            }
            else if (h.Kind == Kind.Command) { await _writer.WaitAsync(e.Cts.Token); gotWriter = true; }
            e.Cts.Token.ThrowIfCancellationRequested();
            var o = await h.Run(ctx, payload);
            // コミット点を過ぎた書き込みは、時間切れ・中断の要求が来ていても成功として返す(半端な状態を返さない)
            if (!e.Committed) e.Cts.Token.ThrowIfCancellationRequested();
            var node = o is null ? null : JsonSerializer.SerializeToNode(o, o.GetType(), Contract.Strict);
            var bytes = node?.ToJsonString().Length ?? 0;
            if (bytes > Contract.MaxMessageBytes) throw new BridgeException(Codes.TooLarge, "result exceeds the message limit", new { bytes });
            return node;
        }
        finally
        {
            if (gotWriter) _writer.Release();
            if (gotJob) lock (_jobLock) { if (ReferenceEquals(_runningJob, e)) _runningJob = null; }
        }
    }

    private JsonNode Hello(JsonElement? payload)
    {
        HelloRequest r;
        try { r = payload is null ? throw new JsonException() : payload.Value.Deserialize<HelloRequest>(Contract.Strict)!; }
        catch (JsonException ex) { throw new BridgeException(Codes.InvalidPayload, "payload does not match the contract", new { path = ex.Path }); }
        if (r.Contract.Split('.')[0] != Contract.Version.Split('.')[0])
            throw new BridgeException(Codes.Version, "contract major version differs", new { server = Contract.Version, client = r.Contract });
        // 再 hello = 画面の読み込み直し。前のページの要求をすべて中断する(返す先が無い)
        foreach (var e in _inflight.Values) { e.Superseded = true; e.Cts.Cancel(); }
        _hello = true;
        var res = new HelloResult
        {
            Contract = Contract.Version, App = _app, LedgerSchema = _ledgerSchema, Types = _handlers.Keys.OrderBy(x => x).ToList(),
            Limits = new HelloLimits { MaxMessageBytes = Contract.MaxMessageBytes, ProgressIntervalMs = Contract.ProgressIntervalMs, QueryDeadlineMs = Contract.DefaultDeadlineMs(Kind.Query), CommandDeadlineMs = Contract.DefaultDeadlineMs(Kind.Command) },
        };
        return JsonSerializer.SerializeToNode(res, Contract.Strict)!;
    }

    private JsonNode Cancel(JsonElement? payload)
    {
        CancelRequest r;
        try { r = payload is null ? throw new JsonException() : payload.Value.Deserialize<CancelRequest>(Contract.Strict)!; }
        catch (JsonException ex) { throw new BridgeException(Codes.InvalidPayload, "payload does not match the contract", new { path = ex.Path }); }
        CancelResult res;
        if (!_inflight.TryGetValue(r.Target, out var e)) res = new CancelResult { Cancelled = false, Reason = "not running" };
        else if (e.Committed) res = new CancelResult { Cancelled = false, Reason = "committed" };
        else { e.CancelledByUser = true; e.Cts.Cancel(); res = new CancelResult { Cancelled = true }; }
        return JsonSerializer.SerializeToNode(res, Contract.Strict)!;
    }

    private (string Code, string Message, object? Details) Map(Exception ex, Entry? e)
    {
        switch (ex)
        {
            case BridgeException b: return (b.Code, b.Message, b.Details);
            case OperationCanceledException:
                return e is { TimedOut: true, CancelledByUser: false } ? (Codes.Timeout, "deadline exceeded", new { source = "server" }) : (Codes.Cancelled, "cancelled", null);
            default:
                // 想定外の例外。内容(メッセージ・スタック)は画面にもログにも出さない(型名と相関用の ref だけ)
                var rf = Guid.NewGuid().ToString("N")[..8];
                _log.Write(new InternalErrorEvent(rf, LogTypeName.Of(ex), LogRequestType.Bridge) { ReqOverride = SafeReq(e?.Id) });
                return (Codes.Internal, "internal error", new { @ref = rf });
        }
    }

    /// <summary>要求の id は画面が付ける文字列。ログには短い安全な形だけを書く。</summary>
    private static string? SafeReq(string? id) => id is not null && System.Text.RegularExpressions.Regex.IsMatch(id, "^[A-Za-z0-9_.:-]{1,40}$") ? id : null;

    private static JsonObject Error(string? id, string code, string message, object? details)
    {
        var err = new JsonObject { ["code"] = code, ["message"] = message, ["retryable"] = Codes.Retryable(code) };
        if (details is not null) err["details"] = JsonSerializer.SerializeToNode(details, Contract.Strict);
        return new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = err };
    }

    /// <summary>送信は 1 件ずつ(進捗と応答の順序を保つ)。</summary>
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private async Task SendAsync(JsonObject m)
    {
        var s = m.ToJsonString();
        await _sendLock.WaitAsync();
        try { await _send(s); } finally { _sendLock.Release(); }
    }
}
