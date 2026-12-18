using System.Security.Cryptography;
using System.Text;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>洗い出しの実行の記録と、候補の振り分け（spec 03 §3.6.6・spec 04 §4.3 の手順 4・5）。人の 1 つの決定 = 1 トランザクション。</summary>
public static class ImpactOps
{
    /// <summary>1 回の洗い出しの見出し（<c>analysis_runs[]</c> に残す。候補の並びそのものは YAML に置かない）。</summary>
    /// <param name="ReplaceStarts">0.81A [仮案-67]: 人が起点を指定した実行なら true（変更要求の起点もこの起点に置き換え、変わったら履歴に残す）。記録した起点でのやり直しは false。</param>
    public sealed record RunRecord(IReadOnlyList<StartSpec> Starts, SourceVersion Source, AnalyzerInfo Analyzer, RulesInfo Rules, InputInfo Input, ResultInfo Result, bool ReplaceStarts = false);

    /// <summary>起点の並びの短い文（履歴の前 → 後・CLI の表示）。例「機能 F2611_001、キーワード memo、関数 MemoService.Search」。</summary>
    public static string DescribeStarts(IEnumerable<StartSpec> starts) =>
        string.Join("、", starts.Select(s => $"{Jp.Name(s.Kind)} " + (s.Kind switch
        {
            StartKind.Feature => s.Feature,
            StartKind.Keyword => s.Keyword,
            _ => s.Anchor?.Symbol is { } sym ? TraceLoop.Core.Impact.ImpactEngine.ShortName(sym) : s.Anchor?.File,
        })));

    /// <summary>振り分ける候補 1 件（解析が付けた距離・理由と、人の決定）。</summary>
    public sealed record ScreenRequest(Anchor Anchor, long? Distance, string Why, Decision Decision, string? Reason, string? Summary, ItemKind Kind = ItemKind.Change);

    public sealed record ScreenOutcome(Anchor Anchor, Decision Decision, string? ItemId, bool Replaced);

    /// <summary>順位づけの規則と実効の重み・予算などのハッシュ（<c>rules.params</c>）。規則や重みを変えたら変わる。</summary>
    public static string ParamsDigest(string profile, params (string Key, string Value)[] values) =>
        "v1:" + Hash12(profile + "|" + string.Join(";", values.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => $"{v.Key}={v.Value}")));

    /// <summary>出した候補の並び（記号 ID と順）のハッシュ（<c>result.digest</c>）。同じ入力で再実行して一致すれば再現できた。</summary>
    public static string Digest(IEnumerable<string> orderedSymbols) => "v1:" + Hash12(string.Join("\u0001", orderedSymbols));

    static string Hash12(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant()[..12];

    static ChangeRequest Open(LedgerSnapshot snap, string crId)
    {
        if (!Ids.C.IsMatch(crId)) throw new LedgerRequestException($"変更要求の ID の形が正しくありません（例 C2611_004）: {crId}");
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
        if (cr.Status is CrStatus.Done or CrStatus.Cancelled) throw new LedgerRequestException($"{crId} は{Jp.Name(cr.Status)}です。洗い出し・振り分けはできません");
        return cr;
    }

    /// <summary>洗い出しの実行を変更要求に記録する。連番（run）を振り、状態が「起票」なら「洗い出し中」に進め、起点が未設定なら今回の起点を写す。</summary>
    public static long RecordRun(LedgerSession session, string crId, RunRecord rec) =>
        session.Run(LogOpType.ImpactRun, (snap, ctx) =>
        {
            var cr = Open(snap, crId);
            var run = (cr.AnalysisRuns.Count == 0 ? 0 : cr.AnalysisRuns.Max(r => r.Run)) + 1;
            var starts = rec.Starts.Select(s => LedgerCodec.WriteStart(s)).ToList();
            var history = cr.History.ToList();
            var status = cr.Status;
            if (status == CrStatus.Filed)
            {
                status = CrStatus.Screening;
                history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(CrStatus.Filed), To = Jp.Name(CrStatus.Screening), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"洗い出し（実行 {run}）" });
            }
            if (rec.ReplaceStarts && rec.Starts.Count == 0) throw new LedgerRequestException("起点がありません。語・機能・関数のどれかを指定してください");
            var replace = rec.ReplaceStarts && cr.Starts.Count > 0 && DescribeStarts(cr.Starts) != DescribeStarts(rec.Starts);
            if (replace)
                history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "starts", From = DescribeStarts(cr.Starts), To = DescribeStarts(rec.Starts), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"洗い出し（実行 {run}）で起点を指定" });
            var next = cr with
            {
                Status = status,
                Starts = cr.Starts.Count == 0 || rec.ReplaceStarts ? rec.Starts : cr.Starts,
                AnalysisRuns = [.. cr.AnalysisRuns, new AnalysisRun { Run = run, At = ctx.At, By = ctx.User, Starts = starts, Source = rec.Source, Analyzer = rec.Analyzer, Rules = rec.Rules, Input = rec.Input, Result = rec.Result }],
                Updated = ctx.Stamp,
                History = history,
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, run);
        });

    /// <summary>候補を振り分ける。対象 → 開発アイテムに <c>C2611_004-01</c> から連番を振る。対象外は理由が必須。要調査は ID を振らない。
    /// すでに附番済み（対象）の候補は変えられない。対象外・要調査の候補は、あとから決め直せる（置き換え）。</summary>
    public static IReadOnlyList<ScreenOutcome> Screen(LedgerSession session, string crId, long run, IReadOnlyList<ScreenRequest> requests) =>
        session.Run(LogOpType.Screen, (snap, ctx) =>
        {
            var cr = Open(snap, crId);
            if (cr.AnalysisRuns.All(r => r.Run != run)) throw new LedgerRequestException($"{crId} に実行 {run} の記録がありません");
            if (requests.Count == 0) throw new LedgerRequestException("振り分ける候補がありません");
            var screening = cr.Screening.ToList();
            var items = cr.Items.ToList();
            var nextItem = items.Select(i => int.TryParse(i.Id[(i.Id.LastIndexOf('-') + 1)..], out var n) ? n : 0).DefaultIfEmpty(0).Max();
            var outcomes = new List<ScreenOutcome>();
            foreach (var rq in requests)
            {
                if (rq.Decision == Decision.Excluded && string.IsNullOrWhiteSpace(rq.Reason)) throw new LedgerRequestException("対象外には理由を 1 行残してください（--reason）");
                var idx = screening.FindIndex(s => s.Run == run && s.Target.Anchor is { } a && a.Root == rq.Anchor.Root && a.Symbol == rq.Anchor.Symbol);
                var replaced = idx >= 0;
                if (replaced && screening[idx].Item is not null) throw new LedgerRequestException($"この候補はすでに {screening[idx].Item} として附番済みです。変えるには開発アイテムの状態を直します");
                string? itemId = null;
                if (rq.Decision == Decision.Target)
                {
                    nextItem++;
                    itemId = $"{cr.Id}-{nextItem:D2}";
                    items.Add(new DevItem
                    {
                        Id = itemId, Kind = rq.Kind, Summary = string.IsNullOrWhiteSpace(rq.Summary) ? DefaultSummary(rq) : rq.Summary.Trim(),
                        Anchor = rq.Anchor, Status = ItemStatus.NotStarted, Created = ctx.Stamp,
                        History = [new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(ItemStatus.NotStarted), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
                    });
                }
                var entry = new Screening
                {
                    Target = new ScreeningTarget(null, null, rq.Anchor, null), Run = run, Distance = rq.Distance, Why = rq.Why, Decision = rq.Decision,
                    Reason = rq.Decision == Decision.Excluded ? rq.Reason!.Trim() : string.IsNullOrWhiteSpace(rq.Reason) ? null : rq.Reason.Trim(), Item = itemId, Decided = ctx.Stamp,
                };
                if (replaced) screening[idx] = entry; else screening.Add(entry);
                outcomes.Add(new ScreenOutcome(rq.Anchor, rq.Decision, itemId, replaced));
            }
            var plan = new OpPlan();
            plan.Put(cr with { Screening = screening, Items = items, Updated = ctx.Stamp });
            return (plan, (IReadOnlyList<ScreenOutcome>)outcomes);
        });

    /// <summary>
    /// 0.81A: 振り分けの決定を取り消して未決に戻す（その実行の <c>screening[]</c> から外す）。附番済み（対象）は戻せない（開発アイテムの状態で直す）。
    /// まだ決めていない候補を含む選択も断る（黙って飛ばさない）。1 回 = 1 トランザクション。戻した件数を返す。
    /// </summary>
    public static int Unscreen(LedgerSession session, string crId, long run, IReadOnlyList<Anchor> anchors) =>
        session.Run(LogOpType.ScreenUndo, (snap, ctx) =>
        {
            var cr = Open(snap, crId);
            if (cr.AnalysisRuns.All(r => r.Run != run)) throw new LedgerRequestException($"{crId} に実行 {run} の記録がありません");
            if (anchors.Count == 0) throw new LedgerRequestException("未決に戻す候補がありません");
            var screening = cr.Screening.ToList();
            foreach (var a in anchors.DistinctBy(x => (x.Root, x.Symbol)))
            {
                var idx = screening.FindIndex(s => s.Run == run && s.Target.Anchor is { } t && t.Root == a.Root && t.Symbol == a.Symbol);
                var name = a.Symbol is { } sym ? TraceLoop.Core.Impact.ImpactEngine.ShortName(sym) : a.File;
                if (idx < 0) throw new LedgerRequestException($"{name} はまだ決めていません（未決の候補は戻せません）");
                if (screening[idx].Item is { } item) throw new LedgerRequestException($"{name} はすでに {item} として附番済みです。戻すには開発アイテムの状態を直します");
                screening.RemoveAt(idx);
            }
            var plan = new OpPlan();
            plan.Put(cr with { Screening = screening, Updated = ctx.Stamp });
            return (plan, anchors.DistinctBy(x => (x.Root, x.Symbol)).Count());
        });

    static string DefaultSummary(ScreenRequest rq)
    {
        var name = rq.Anchor.Symbol is { } s ? s.Split('(')[0].Split('.').TakeLast(2).Aggregate((a, b) => a + "." + b) : rq.Anchor.File;
        return rq.Kind switch { ItemKind.Impact => $"{name} への影響を確かめる", ItemKind.AddTest => $"{name} のテストを足す", ItemKind.DocUpdate => $"{name} に関する文書を直す", _ => $"{name} を変更する" };
    }
}
