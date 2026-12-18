using System.Text.RegularExpressions;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace screen</c>: 洗い出し（<c>trace impact --cr</c>）で保存した候補を、人が「対象・対象外・要調査」に振り分け、対象には開発アイテムの ID を振って台帳（YAML）に残す
/// （spec 04 §4.3 の手順 4・5）。決定を付けずに呼ぶと、候補の一覧と決定の状況を出す。出力には関数名が入る（端末だけ）。
/// </summary>
static class ScreenCommand
{
    public sealed record Options(string Cr, long? Run, IReadOnlyList<string> Ranks, IReadOnlyList<string> Functions, string? Decision, string? Reason, string? Summary, string? Kind, bool All, bool Undo = false);

    public static int Run(string? ledgerFlag, Options o, CmdCtx c)
    {
        var (dir, code) = Commands.Open(ledgerFlag, c);
        if (dir is null) return code;
        var snap = LedgerStore.Load(dir);
        if (!snap.ChangeRequests.TryGetValue(o.Cr, out var cr)) { c.Err.WriteLine($"E_NOT_FOUND: 変更要求が台帳にありません: {o.Cr}"); return TraceApp.Usage; }
        if (cr.AnalysisRuns.Count == 0) { c.Err.WriteLine($"E_NOT_FOUND: {o.Cr} にはまだ洗い出しの記録がありません。`trace impact --cr {o.Cr} -k <語>` を実行してください"); return TraceApp.CheckFailed; }
        var run = o.Run ?? cr.AnalysisRuns.Max(r => r.Run);
        if (cr.AnalysisRuns.All(r => r.Run != run)) { c.Err.WriteLine($"E_NOT_FOUND: {o.Cr} に実行 {run} の記録がありません"); return TraceApp.Usage; }

        var index = new LedgerIndex(dir);
        var cands = index.LoadCandidates(o.Cr, run);
        if (cands.Count == 0)
        {
            c.Err.WriteLine($"E_NOT_FOUND: 実行 {run} の候補が索引にありません（古くなって削除された、または索引を作り直した）。`trace impact --cr {o.Cr}` をもう一度実行してください");
            return TraceApp.CheckFailed;
        }
        var decided = cr.Screening.Where(s => s.Run == run && s.Target.Anchor?.Symbol is not null).ToDictionary(s => s.Target.Anchor!.Symbol!, s => s, StringComparer.Ordinal);

        if (o.Undo && o.Decision is not null) { c.Err.WriteLine("E_BAD_REQUEST: --undo と --decision は同時に使えません"); return TraceApp.Usage; }
        if (o.Decision is null && !o.Undo)
        {
            if (o.Ranks.Count > 0 || o.Functions.Count > 0) { c.Err.WriteLine("E_BAD_REQUEST: 候補を指定するときは --decision（対象 / 対象外 / 要調査）も指定してください"); return TraceApp.Usage; }
            return List(c, cr, run, cands, decided, o.All);
        }

        // ---- 決定 ----
        var decision = Decision.Investigate;
        if (!o.Undo && !Jp.TryParse(o.Decision!, out decision)) { c.Err.WriteLine($"E_BAD_REQUEST: --decision は {string.Join(" / ", Jp.Names<Decision>())} のどれかです（{o.Decision}）"); return TraceApp.Usage; }
        var kind = ItemKind.Change;
        if (o.Kind is not null && !Jp.TryParse(o.Kind, out kind)) { c.Err.WriteLine($"E_BAD_REQUEST: --kind は {string.Join(" / ", Jp.Names<ItemKind>())} のどれかです（{o.Kind}）"); return TraceApp.Usage; }
        if (o.Ranks.Count == 0 && o.Functions.Count == 0) { c.Err.WriteLine((o.Undo ? "E_BAD_REQUEST: 未決に戻す候補を" : "E_BAD_REQUEST: 振り分ける候補を") + " --rank（順位）か --fn（関数名の一部）で指定してください"); return TraceApp.Usage; }

        var pick = new List<CandidateRow>();
        var ranks = ParseRanks(o.Ranks, out var badRank);
        if (badRank is not null) { c.Err.WriteLine($"E_BAD_REQUEST: 順位の書き方が正しくありません: {badRank}（例 1,3,5-8）"); return TraceApp.Usage; }
        foreach (var r in ranks)
        {
            var hit = cands.FirstOrDefault(x => x.Rank == r);
            if (hit is null) { c.Err.WriteLine($"E_NOT_FOUND: 順位 {r} の候補は保存されていません（保存は 1〜{cands.Max(x => x.Rank)} 位）"); return TraceApp.Usage; }
            pick.Add(hit);
        }
        foreach (var f in o.Functions.SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var hits = cands.Where(x => x.Symbol.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) { c.Err.WriteLine($"E_NOT_FOUND: 「{f}」に合う候補がありません"); return TraceApp.Usage; }
            if (hits.Count > 1) { c.Err.WriteLine($"E_BAD_REQUEST: 「{f}」は {hits.Count} 件の候補に合います。1 件に絞るか --rank で順位を指定してください（{string.Join("・", hits.Take(5).Select(x => x.Rank))}…）"); return TraceApp.Usage; }
            pick.Add(hits[0]);
        }
        pick = [.. pick.DistinctBy(x => x.Rank)];

        if (o.Undo)
        {
            // 0.81A: 決定を取り消して未決に戻す（附番済み・未決の候補を含めば全体を断る）
            try
            {
                var n = ImpactOps.Unscreen(c.Session(dir), o.Cr, run, [.. pick.Select(x => new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash })]);
                foreach (var p in pick) c.Out.WriteLine($"{p.Rank,4} 位 未決に戻しました  {Short(p.Symbol)}");
                c.Out.WriteLine($"{n} 件を未決に戻しました。ファイル: changes/{o.Cr}.yml");
                return TraceApp.Ok;
            }
            catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
            catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
        }

        var reqs = pick.Select(x => new ImpactOps.ScreenRequest(
            new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash },
            x.Dist < 0 ? null : x.Dist, x.Why, decision, o.Reason, o.Summary, kind)).ToList();
        try
        {
            var outcomes = ImpactOps.Screen(c.Session(dir), o.Cr, run, reqs);
            for (var i = 0; i < outcomes.Count; i++)
            {
                var oc = outcomes[i]; var p = pick[i];
                c.Out.WriteLine($"{p.Rank,4} 位 {Jp.Name(oc.Decision)}{(oc.ItemId is null ? "" : $" → {oc.ItemId}")}{(oc.Replaced ? "（決め直し）" : "")}  {Short(p.Symbol)}");
            }
            var items = outcomes.Count(x => x.ItemId is not null);
            c.Out.WriteLine($"{outcomes.Count} 件を{Jp.Name(decision)}に振り分けました（開発アイテム {items} 件）。ファイル: changes/{o.Cr}.yml");
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    static int List(CmdCtx c, ChangeRequest cr, long run, IReadOnlyList<CandidateRow> cands, Dictionary<string, Screening> decided, bool all)
    {
        var r = cr.AnalysisRuns.First(x => x.Run == run);
        var budget = (int)r.Result.Shown;
        var shown = cands.Where(x => all || x.InBudget).ToList();
        var done = cands.Count(x => x.InBudget && decided.ContainsKey(x.Symbol));
        c.Out.WriteLine($"{cr.Id} 「{cr.Title}」（{Jp.Name(cr.Status)}）実行 {run}: 候補 {budget} 件のうち決定済み {done} 件・未決 {budget - done} 件");
        if (r.Input.Level != InputLevel.Good) c.Out.WriteLine($"  警告: この実行の解析の入力の品質は「{Jp.Name(r.Input.Level)}」です。結果に取りこぼしが出る可能性があります");
        foreach (var x in shown)
        {
            decided.TryGetValue(x.Symbol, out var d);
            var state = d is null ? "未決" : $"{Jp.Name(d.Decision)}{(d.Item is null ? "" : $" {d.Item}")}";
            c.Out.WriteLine($"{x.Rank,4} 位 {x.Score,6:0.0} {(x.InBudget ? "候補" : "圏外")} [{state}] {Short(x.Symbol)}  ({x.File})");
            c.Out.WriteLine($"        {x.Why}");
        }
        c.Out.WriteLine($"決めるには `trace screen {cr.Id} --run {run} --rank 1,3-5 --decision 対象|対象外|要調査 [--reason …]`");
        return TraceApp.Ok;
    }

    /// <summary>「1,3,5-8」を順位の列にする。</summary>
    static List<int> ParseRanks(IEnumerable<string> specs, out string? bad)
    {
        bad = null;
        var res = new List<int>();
        foreach (var part in specs.SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var m = Regex.Match(part, @"^(\d+)(?:-(\d+))?$");
            if (!m.Success) { bad = part; return res; }
            var a = int.Parse(m.Groups[1].Value); var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a;
            if (b < a || b - a > 500) { bad = part; return res; }
            for (var i = a; i <= b; i++) res.Add(i);
        }
        return res;
    }

    static string Short(string symbol) => TraceLoop.Core.Impact.ImpactEngine.ShortName(symbol);
}
