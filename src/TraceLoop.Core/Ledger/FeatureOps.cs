using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>機能 F の確定・改名（spec 04 §4.2 手順 4）。人の 1 つの決定 = 1 トランザクション。</summary>
public static class FeatureOps
{
    /// <summary>確定する候補 1 件分の素材（候補の名前 <c>key</c>、入口、含める記号）。</summary>
    public sealed record Draft(string Key, IReadOnlyList<ScopeEntry> Entries, IReadOnlyList<Anchor> Include);

    /// <summary>候補から確定の素材を作る。入口で分けた候補は入口で範囲を表し、型ごとの候補は型を含める。</summary>
    public static Draft DraftOf(Impact.FeatureCandidate x, string rootName)
    {
        Anchor Fn(Analysis.AnalysisSymbol s) => new() { Root = rootName, File = s.File, Kind = AnchorKind.Function, Symbol = s.Symbol, Hash = s.Hash };
        var entries = x.Entries.Select(e => new ScopeEntry(Fn(e.Symbol), e.Kind, e.Certainty)).ToList();
        var typeAnchor = new Anchor { Root = rootName, File = x.Files[0], Kind = AnchorKind.Type, Symbol = x.Type };
        var include = !x.Split || entries.Count == 0 ? new List<Anchor> { typeAnchor } : [];
        return new Draft(x.Key, entries, include);
    }

    /// <summary>候補の名前（<c>origin.note</c> に残したもの）から、確定済みの機能の ID を引く。</summary>
    public static IReadOnlyDictionary<string, string> AcceptedKeys(LedgerSnapshot snap)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in snap.Features.Values.OrderBy(f => f.Id, StringComparer.Ordinal))
            if (f.Origin is { Kind: OriginKind.Reverse, Note: { } note })
                foreach (var k in note.Split(" | ", StringSplitOptions.RemoveEmptyEntries)) res.TryAdd(k, f.Id);
        return res;
    }

    /// <summary>大半（この割合以上）の関数が、すでにある 1 つの機能の範囲にあるとき「その機能に含まれる」とみなす（H、[仮案-63]）。</summary>
    public const double CoveredRatio = 0.8;

    /// <summary>
    /// 確定済みの印（<c>origin.note</c>）の無い候補が、すでにある機能の範囲に含まれているか（取り込んだ機能・手で直した機能は印が無く、二重に確定できてしまう）。
    /// 候補の関数のうち <see cref="CoveredRatio"/> 以上が 1 つの有効な機能の範囲にあれば、その機能の ID と割合を返す（最も多い機能・同数は ID 順）。確定済みの候補は含めない。
    /// 機能 × 関数の総当たりにしない（機能ごとの関数の集合を 1 回作り、候補は関数ごとに引く）。
    /// </summary>
    public static IReadOnlyDictionary<string, (string Feature, double Ratio)> CoveredCandidates(LedgerSnapshot snap, Index.AnalysisGraph graph, IEnumerable<Impact.FeatureCandidate> candidates)
    {
        var accepted = AcceptedKeys(snap);
        var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var f in snap.Features.Values.Where(f => f.Status == RecordStatus.Active && f.Scope is not null).OrderBy(f => f.Id, StringComparer.Ordinal))
            foreach (var s in Impact.FeatureCandidates.Resolve(f, graph))
                (owners.TryGetValue(s, out var l) ? l : owners[s] = []).Add(f.Id);
        var res = new Dictionary<string, (string, double)>(StringComparer.Ordinal);
        foreach (var c in candidates)
        {
            if (accepted.ContainsKey(c.Key) || c.Members.Count == 0) continue;
            var count = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var m in c.Members)
                if (owners.TryGetValue(m.Symbol, out var fs)) foreach (var f in fs) count[f] = count.GetValueOrDefault(f) + 1;
            if (count.Count == 0) continue;
            var best = count.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).First();
            var ratio = (double)best.Value / c.Members.Count;
            if (ratio >= CoveredRatio) res[c.Key] = (best.Key, ratio);
        }
        return res;
    }

    /// <summary>候補を機能として確定する（複数なら 1 つに結合）。名前は人が付ける。すでに確定済みの候補は拒否する。</summary>
    public static Feature Accept(LedgerSession session, string name, string? summary, IReadOnlyList<Draft> drafts) =>
        session.Run(LogOpType.FeatureNew, (snap, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(name)) throw new LedgerRequestException("機能の名前を付けてください（--name）");
            if (drafts.Count == 0) throw new LedgerRequestException("確定する候補がありません");
            var accepted = AcceptedKeys(snap);
            foreach (var d in drafts)
                if (accepted.TryGetValue(d.Key, out var fid)) throw new LedgerRequestException($"この候補はすでに {fid} として確定済みです");
            var yymm = LedgerOps.YyMm(ctx.Now);
            var n = IdAllocator.Next(snap, 'F', yymm);
            var entries = drafts.SelectMany(d => d.Entries).DistinctBy(e => e.Anchor.Symbol).ToList();
            var include = drafts.SelectMany(d => d.Include).DistinctBy(a => a.Symbol).ToList();
            var f = new Feature
            {
                Id = IdAllocator.Format('F', yymm, n), Name = name.Trim(), Summary = string.IsNullOrWhiteSpace(summary) ? null : summary.Trim(), Status = RecordStatus.Active,
                Origin = new Origin(OriginKind.Reverse, ctx.Now.ToString("yyyy-MM-dd"), string.Join(" | ", drafts.Select(d => d.Key))),
                Scope = new Scope(entries, include, []),
                Created = ctx.Stamp,
                History = [new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(RecordStatus.Active), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
            };
            var plan = new OpPlan();
            plan.Put(f);
            plan.Put(IdAllocator.Advance(snap, 'F', yymm, n));
            return (plan, f);
        });

    /// <summary>機能の名前を付け直す（履歴に残る）。</summary>
    public static Feature Rename(LedgerSession session, string id, string newName) =>
        session.Run(LogOpType.FeatureRename, (snap, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(newName)) throw new LedgerRequestException("新しい名前が空です");
            if (!snap.Features.TryGetValue(id, out var f)) throw new LedgerRequestException($"機能が台帳にありません: {id}");
            var nn = newName.Trim();
            if (nn == f.Name) throw new LedgerRequestException("名前が今と同じです");
            var next = f with
            {
                Name = nn, Updated = ctx.Stamp,
                History = [.. f.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "name", From = f.Name, To = nn, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });
}
