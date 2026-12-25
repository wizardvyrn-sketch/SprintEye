using TraceLoop.Core.Ledger;

namespace TraceLoop.Cli;

/// <summary><c>trace item add / status</c> と <c>trace cr status</c>（spec 03 §3.6.6）。洗い出しの候補を経ない仕事の記録と、状態の変更。</summary>
static class ItemCommand
{
    static int Guard(CmdCtx c, Action act)
    {
        try { act(); return TraceApp.Ok; }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    /// <summary>0.90A: 開発アイテムの ID か取り込みの key → ID（<see cref="ItemOps.ResolveId"/>。見つからない・複数は LedgerRequestException）。</summary>
    internal static string Id(string dir, string text) => ItemOps.ResolveId(LedgerStore.Load(dir), text);

    public static int Add(string? ledgerFlag, string cr, string summary, string? kind, string? feature, string? status, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var k = ItemKind.Change;
        if (kind is not null && !Jp.TryParse(kind, out k)) { c.Err.WriteLine($"E_BAD_REQUEST: --kind は {string.Join(" / ", Jp.Names<ItemKind>())} のどれかです（{kind}）"); return TraceApp.Usage; }
        var s = ItemStatus.NotStarted;
        if (status is not null && !Jp.TryParse(status, out s)) { c.Err.WriteLine($"E_BAD_REQUEST: --status は {string.Join(" / ", Jp.Names<ItemStatus>())} のどれかです（{status}）"); return TraceApp.Usage; }
        return Guard(c, () =>
        {
            var it = ItemOps.Add(c.Session(dir), cr, summary, k, feature, s);
            c.Out.WriteLine($"足しました: {it.Id}（{Jp.Name(it.Kind)}・{Jp.Name(it.Status)}）{(feature is null ? "" : $"  機能: {feature}")}");
        });
    }

    public static int Status(string? ledgerFlag, string item, string status, string? reason, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        if (!Jp.TryParse<ItemStatus>(status, out var s)) { c.Err.WriteLine($"E_BAD_REQUEST: 状態は {string.Join(" / ", Jp.Names<ItemStatus>())} のどれかです（{status}）"); return TraceApp.Usage; }
        return Guard(c, () => { var it = ItemOps.SetStatus(c.Session(dir), Id(dir, item), s, reason); c.Out.WriteLine($"状態を変えました: {it.Id} → {Jp.Name(it.Status)}"); });
    }

    public static int Reconfirm(string? ledgerFlag, string item, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => { var it = ItemOps.ReconfirmDecision(c.Session(dir), Id(dir, item)); c.Out.WriteLine($"決定の変更を確かめ直しました: {it.Id}（根拠の案 {it.DecidedBy}）"); });
    }

    public sealed record BulkOptions(string? Cr, IReadOnlyList<string> From, string? Match, string? Kind, string? Feature, bool DryRun, string? To, string? Method, string? Reason, string? Note);

    /// <summary>条件から対象を選ぶ（共通）。条件の誤りは false。</summary>
    static bool Pick(BulkOptions o, LedgerSnapshot snap, CmdCtx c, out IReadOnlyList<DevItem> picked)
    {
        picked = [];
        if (string.IsNullOrWhiteSpace(o.Cr)) { c.Err.WriteLine("E_BAD_REQUEST: --cr で変更要求の ID を指定してください（一括の操作は 1 つの変更要求の中だけ）"); return false; }
        var sts = new List<ItemStatus>();
        foreach (var s in o.From.SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (!Jp.TryParse<ItemStatus>(s, out var st)) { c.Err.WriteLine($"E_BAD_REQUEST: --from は {string.Join(" / ", Jp.Names<ItemStatus>())} のどれかです（{s}）"); return false; }
            sts.Add(st);
        }
        ItemKind? kind = null;
        if (o.Kind is not null) { if (!Jp.TryParse<ItemKind>(o.Kind, out var k)) { c.Err.WriteLine($"E_BAD_REQUEST: --kind は {string.Join(" / ", Jp.Names<ItemKind>())} のどれかです（{o.Kind}）"); return false; } kind = k; }
        try { picked = ItemBulk.Select(snap, new ItemFilter(o.Cr, sts, string.IsNullOrWhiteSpace(o.Match) ? null : o.Match, kind, o.Feature)); return true; }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return false; }
    }

    static void Preview(IReadOnlyList<DevItem> items, CmdCtx c)
    {
        foreach (var i in items.Take(15)) c.Out.WriteLine($"  {i.Id} [{Jp.Name(i.Status)}] {(i.Summary.Length > 60 ? i.Summary[..59] + "…" : i.Summary)}");
        if (items.Count > 15) c.Out.WriteLine($"  ほか {items.Count - 15} 件");
    }

    // ---- trace item bulk-verify / bulk-status（D）----
    public static int BulkVerify(string? ledgerFlag, BulkOptions o, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        if (o.Method is null || !Jp.TryParse<VerifyMethod>(o.Method, out var m)) { c.Err.WriteLine($"E_BAD_REQUEST: --method は {string.Join(" / ", Jp.Names<VerifyMethod>())} のどれかです（{o.Method}）"); return TraceApp.Usage; }
        var snap = LedgerStore.Load(dir);
        if (!Pick(o, snap, c, out var picked)) return TraceApp.Usage;
        var ok = picked.Where(i => CrOps.CanVerify(i, m)).ToList();
        c.Out.WriteLine($"{o.Cr}: 条件に合うアイテム {picked.Count} 件のうち、確認済みにできるもの {ok.Count} 件" + (picked.Count > ok.Count ? $"（できない状態の {picked.Count - ok.Count} 件は除きます）" : ""));
        Preview(ok, c);
        if (ok.Count == 0) { c.Err.WriteLine("E_BAD_REQUEST: 対象がありません（--from・--match などの条件を確かめてください）"); return TraceApp.Usage; }
        if (o.DryRun) { c.Out.WriteLine("（--dry-run: 書きません）"); return TraceApp.Ok; }
        return Guard(c, () => { var r = ItemBulk.VerifyMany(c.Session(dir), [.. ok.Select(i => i.Id)], m, o.Note); c.Out.WriteLine($"確認済みにしました: {r.Count} 件（{Jp.Name(m)}）"); });
    }

    public static int BulkStatus(string? ledgerFlag, BulkOptions o, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        if (o.To is null || !Jp.TryParse<ItemStatus>(o.To, out var to)) { c.Err.WriteLine($"E_BAD_REQUEST: --to は {string.Join(" / ", Jp.Names<ItemStatus>())} のどれかです（{o.To}）"); return TraceApp.Usage; }
        var snap = LedgerStore.Load(dir);
        if (!Pick(o, snap, c, out var picked)) return TraceApp.Usage;
        var ok = picked.Where(i => i.Status != to).ToList();
        c.Out.WriteLine($"{o.Cr}: 条件に合うアイテム {picked.Count} 件のうち、「{Jp.Name(to)}」にするもの {ok.Count} 件" + (picked.Count > ok.Count ? $"（すでに同じ状態の {picked.Count - ok.Count} 件は除きます）" : ""));
        Preview(ok, c);
        if (ok.Count == 0) { c.Err.WriteLine("E_BAD_REQUEST: 対象がありません（--from・--match などの条件を確かめてください）"); return TraceApp.Usage; }
        if (o.DryRun) { c.Out.WriteLine("（--dry-run: 書きません）"); return TraceApp.Ok; }
        return Guard(c, () => { var r = ItemBulk.SetStatusMany(c.Session(dir), [.. ok.Select(i => i.Id)], to, o.Reason); c.Out.WriteLine($"状態を変えました: {r.Count} 件 → {Jp.Name(to)}"); });
    }

    public static int CrReopen(string? ledgerFlag, string cr, string? reason, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => { var r = CrOps.Reopen(c.Session(dir), cr, reason); c.Out.WriteLine($"開き直しました: {r.Id} → {Jp.Name(r.Status)}"); });
    }

    public static int CrClose(string? ledgerFlag, string cr, bool force, string? reason, string? carryOver, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () =>
        {
            var r = CrOps.Close(c.Session(dir), cr, force, reason, carryOver);
            c.Out.WriteLine($"完了にしました: {r.Id}{(r.Closed?.Forced == true ? "（強制）" : "")}{(r.Closed?.Reason is { } why ? $" — {why}" : "")}");
        });
    }

    public static int CrCancel(string? ledgerFlag, string cr, string? reason, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => { var r = CrOps.Cancel(c.Session(dir), cr, reason); c.Out.WriteLine($"中止にしました: {r.Id}"); });
    }

    public static int Verify(string? ledgerFlag, string item, string? method, string? note, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        if (method is null || !Jp.TryParse<VerifyMethod>(method, out var m)) { c.Err.WriteLine($"E_BAD_REQUEST: --method は {string.Join(" / ", Jp.Names<VerifyMethod>())} のどれかです（{method}）"); return TraceApp.Usage; }
        return Guard(c, () => { var it = CrOps.Verify(c.Session(dir), Id(dir, item), m, note); c.Out.WriteLine($"確認済みにしました: {it.Id}（{Jp.Name(m)}）"); });
    }

    public static int CrStatus(string? ledgerFlag, string cr, string status, string? reason, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        if (!Jp.TryParse<Core.Ledger.CrStatus>(status, out var s)) { c.Err.WriteLine($"E_BAD_REQUEST: 状態は {string.Join(" / ", Jp.Names<Core.Ledger.CrStatus>())} のどれかです（{status}）"); return TraceApp.Usage; }
        return Guard(c, () => { var r = ItemOps.SetCrStatus(c.Session(dir), cr, s, reason); c.Out.WriteLine($"状態を変えました: {r.Id} → {Jp.Name(r.Status)}"); });
    }
}
