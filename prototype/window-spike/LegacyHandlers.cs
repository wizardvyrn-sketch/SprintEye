using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindowSpike;

/// <summary>窓の自己検査(wwwroot・wwwroot-react の画面)と bridge-test が使う診断用の要求。製品では登録しない。</summary>
public static class LegacyHandlers
{
    public static void Register(Bridge b)
    {
        b.Register<JsonElement, object>("ping", Kind.Query, (_, p) => Task.FromResult<object>(new { echo = p, serverTicks = Environment.TickCount64 }));
        b.Register<Empty, object>("fail", Kind.Query, (_, _) => throw new BridgeException("E_TEST", "intentional failure"));
        b.Register<BigRequest, object>("big", Kind.Query, (_, p) => Task.FromResult<object>(new { blob = new string('x', Math.Max(0, p.Kb) * 1024) }));
        b.Register<SlowRequest, object>("slow", Kind.Job, async (ctx, p) =>
        {
            for (var i = 1; i <= p.Steps; i++) { await Task.Delay(p.StepMs, ctx.Ct); await ctx.ProgressAsync("slow", i, p.Steps); }
            return new { done = p.Steps };
        });
        b.Register<JsonElement, object>("selftest.report", Kind.Query, (_, p) => { b.SelfTestReport.TrySetResult(JsonNode.Parse(p.GetRawText())); return Task.FromResult<object>(new { received = true }); });
    }
}

public sealed record BigRequest { public required int Kb { get; init; } }
public sealed record SlowRequest { public required int Steps { get; init; } public int StepMs { get; init; } = 10; }
