namespace TraceLoop.Core.Ledger;

/// <summary>ID の払い出し（spec 03 §3.1・§3.6.10）。通番は「接頭辞 × 登録年月」ごとに 001 から。999 を超えたら桁が増える。</summary>
public static class IdAllocator
{
    /// <summary>次の通番。seq.yml の値と、台帳にすでにある ID の最大値の大きい方の次（seq.yml を失っても再利用は起きない）。</summary>
    public static long Next(LedgerSnapshot s, char prefix, string yymm)
    {
        var counter = s.Seq is { } seq && seq.Counters.TryGetValue(prefix.ToString(), out var inner) && inner.TryGetValue(yymm, out var v) ? v : 0;
        long max = 0;
        foreach (var id in s.PresentIds)
            if (Ids.TryParse(id, out var p, out var ym, out var n) && p == prefix && ym == yymm && !id.Contains('-')) max = Math.Max(max, n);
        return Math.Max(counter, max) + 1;
    }

    public static string Format(char prefix, string yymm, long n) => $"{prefix}{yymm}_{n:D3}";

    /// <summary>seq.yml が無いとき、各ファイルの最大の ID から作り直す（ID は消さない決まりなので再利用は起きない。spec 03 §3.6.10）。</summary>
    static Dictionary<string, IReadOnlyDictionary<string, long>> Rebuild(LedgerSnapshot s)
    {
        var result = new Dictionary<string, Dictionary<string, long>>();
        foreach (var id in s.PresentIds)
            if (Ids.TryParse(id, out var p, out var ym, out var n) && !id.Contains('-'))
            {
                var inner = result.TryGetValue(p.ToString(), out var e) ? e : result[p.ToString()] = [];
                inner[ym] = Math.Max(inner.GetValueOrDefault(ym), n);
            }
        return result.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, long>)kv.Value);
    }

    /// <summary>通番を進めた seq（seq.yml が無ければ新しく作る）。</summary>
    public static Seq Advance(LedgerSnapshot s, char prefix, string yymm, long n)
    {
        var counters = (s.Seq?.Counters ?? Rebuild(s))
            .ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<string, long>)new Dictionary<string, long>(kv.Value));
        var inner = counters.TryGetValue(prefix.ToString(), out var existing) ? new Dictionary<string, long>(existing) : [];
        inner[yymm] = n;
        counters[prefix.ToString()] = inner;
        return new Seq(counters, s.Seq?.TempIds ?? new Dictionary<string, string>());
    }
}

/// <summary>台帳への書き込み操作（人の 1 つの決定 = 1 トランザクション）。</summary>
public static class LedgerOps
{
    public static string YyMm(DateTimeOffset now) => now.ToString("yyMM");

    /// <summary>変更要求を起票する（<c>trace cr new</c>）。状態は「起票」。起点が機能のときは、その機能が台帳にあることを先に確かめる。</summary>
    public static ChangeRequest RegisterChangeRequest(LedgerSession session, string title, string? background = null, string? fromFeature = null)
    {
        if (string.IsNullOrWhiteSpace(title)) throw new LedgerRequestException("題名が空です");
        if (fromFeature is not null && !Ids.F.IsMatch(fromFeature)) throw new LedgerRequestException($"機能の ID の形が正しくありません（例 F2611_001）: {fromFeature}");

        return session.Run(Logging.LogOpType.CrNew, (snap, ctx) =>
        {
            if (fromFeature is not null && !snap.PresentIds.Contains(fromFeature) && !snap.Features.Values.Any(f => f.FormerIds.Contains(fromFeature)))
                throw new LedgerRequestException($"起点の機能が台帳にありません: {fromFeature}");
            var yymm = YyMm(ctx.Now);
            var n = IdAllocator.Next(snap, 'C', yymm);
            var cr = new ChangeRequest
            {
                Id = IdAllocator.Format('C', yymm, n),
                Title = title.Trim(),
                Background = string.IsNullOrWhiteSpace(background) ? null : background.Trim(),
                Status = CrStatus.Filed,
                Starts = fromFeature is null ? [] : [new StartSpec(StartKind.Feature, fromFeature, null, null)],
                Created = ctx.Stamp,
                History = [new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(CrStatus.Filed), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
            };
            var plan = new OpPlan();
            plan.Put(cr);
            plan.Put(IdAllocator.Advance(snap, 'C', yymm, n));   // 採番記録と新しい ID のファイルは同じ操作に入れる
            return (plan, cr);
        });
    }
}
