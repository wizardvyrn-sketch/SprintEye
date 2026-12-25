using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Bridge;

/// <summary>
/// システムマップの 1 枚分を、台帳（YAML）と解析結果（SQLite）から導出する（spec 05 §5.5）。保存しない値だけを返す。
/// v0 の規則 [仮案-44]（検査事項・テスト結果・人の確認・「要確認」の計算ができたら、リングと健全度をこの先で置き換える）:
/// 機能の関数 = 入口 + 含める型・関数 − 外すもの（<see cref="FeatureCandidates.Resolve"/>）。開発アイテムは、anchor の記号がその関数に含まれるか、<c>function</c> がその機能なら、その機能に属する。
/// リング: 実装＝関数があれば ok・なければ gap／検査事項＝検査事項 T が全部既存テストに対応づいていれば ok・一部なら partial・無ければ unlinked／テスト結果・人の確認＝unlinked（未実装）／協議＝関連する協議が無ければ unlinked・すべて決着で ok・未回答があれば gap・決定待ちだけなら partial。
/// 健全度: gap が 1 つでもあるか協議待ちのアイテムがあれば「要対応」、未了のアイテム・partial があれば「要確認」、それ以外は「良好」。
/// </summary>
public static class MapBuilder
{
    const int MaxData = 40;

    public static MapResult Build(string ledgerDir, string? rootOpt, TimeProvider? clock = null)
    {
        var snap = LedgerStore.Load(ledgerDir);
        if (snap.Config is not { } cfg) throw new BridgeException(Codes.LedgerInvalid, "ledger.yml を読めません（trace check で原因を確認してください）");
        var index = new LedgerIndex(ledgerDir);
        var root = rootOpt is not null ? cfg.Roots.FirstOrDefault(r => r.Name == rootOpt) : cfg.Roots.FirstOrDefault(r => index.GetAnalysisState(r.Name) is not null) ?? cfg.Roots.FirstOrDefault();
        var graph = root is not null && index.GetAnalysisState(root.Name) is not null ? index.LoadGraph(root.Name) : null;
        var level = root is null ? null : index.GetAnalysisState(root.Name)?.LevelLabel;
        var today = DateOnly.FromDateTime((clock ?? AmbientClock.Default).GetLocalNow().DateTime);
        var rootPath = root is null ? null : snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path;
        return Build(snap, cfg.System, graph, root?.Name, level, today, RootDisk.Probe(rootPath));
    }

    public static MapResult Build(LedgerSnapshot snap, string system, AnalysisGraph? graph, string? root, string? level, DateOnly today, Func<string, bool, DiskState>? disk = null)
    {
        var features = snap.Features.Values.Where(f => f.Status == RecordStatus.Active).OrderBy(f => f.Id, StringComparer.Ordinal).ToList();

        // 機能 → 関数の集合（解析結果があるときだけ）
        var funcs = features.ToDictionary(f => f.Id, f => graph is null ? new HashSet<string>() : FeatureCandidates.Resolve(f, graph).ToHashSet(StringComparer.Ordinal));
        string? FeatureOf(string? symbol, string? fn)
        {
            if (fn is not null && funcs.ContainsKey(fn)) return fn;
            if (symbol is null) return null;
            return features.FirstOrDefault(f => funcs[f.Id].Contains(symbol))?.Id;
        }

        // 開発アイテム
        var items = snap.ChangeRequests.Values.OrderBy(c => c.Id, StringComparer.Ordinal).SelectMany(c => c.Items.Select(i => (Cr: c, Item: i, Feature: FeatureOf(i.Anchor?.Symbol, i.Function)))).ToList();
        var itemByFeature = items.Where(x => x.Feature is not null).ToLookup(x => x.Feature!);
        static bool Open(ItemStatus s) => s is ItemStatus.NotStarted or ItemStatus.Waiting or ItemStatus.Implemented or ItemStatus.Tested;   // 確認済み・対象外以外

        // 協議: 関連する機能（refs の F、止めているアイテムの機能）
        var blockedBy = items.Where(x => x.Item.WaitingFor.Count > 0).SelectMany(x => x.Item.WaitingFor.Select(q => (q, x.Item.Id, x.Feature))).ToLookup(x => x.q);
        var talks = snap.Discussions.Values.OrderBy(q => q.Id, StringComparer.Ordinal).Select(q =>
        {
            var fs = q.Refs.Select(r => r.To).Where(funcs.ContainsKey).Concat(blockedBy[q.Id].Select(b => b.Feature).Where(x => x is not null).Select(x => x!)).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            int? el = q.Asked?.At is { Length: >= 10 } at && DateOnly.TryParse(at[..10], out var d) ? Math.Max(0, today.DayNumber - d.DayNumber) : null;
            return new MapTalk { Id = q.Id, Title = q.Title, Status = Jp.Name(q.Status), Features = fs, Blocks = [.. blockedBy[q.Id].Select(b => b.Id).Distinct()], Elapsed = el };
        }).ToList();
        var talkStatus = snap.Discussions.Values.ToDictionary(q => q.Id, q => q.Status);

        // データ: 機能の関数が読む・書くもの（解析の確実な結果。推定は解析部品がまだ返さない）
        var edges = new List<MapEdge>(); var dataStats = new Dictionary<string, (HashSet<string> Readers, HashSet<string> Writers)>();
        if (graph is not null)
        {
            var bySym = graph.Data.GroupBy(d => d.Symbol, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            foreach (var f in features)
            {
                var per = new Dictionary<string, (bool R, bool W, int N, bool Inferred)>();
                foreach (var fn in funcs[f.Id])
                    if (bySym.TryGetValue(fn, out var ds))
                        foreach (var d in ds)
                        {
                            var cur = per.GetValueOrDefault(d.Target);
                            per[d.Target] = (cur.R || d.Access is "read" or "both", cur.W || d.Access is "write" or "both", cur.N + d.Count, cur.Inferred || d.Certainty != "確実");
                        }
                foreach (var (target, v) in per)
                {
                    edges.Add(new MapEdge { Feature = f.Id, Data = target, Access = v is { R: true, W: true } ? "both" : v.W ? "write" : "read", Weight = v.N, Certainty = v.Inferred ? "推定" : "確実" });
                    var st = dataStats.TryGetValue(target, out var s0) ? s0 : (new HashSet<string>(), new HashSet<string>());
                    if (v.R) st.Item1.Add(f.Id);
                    if (v.W) st.Item2.Add(f.Id);
                    dataStats[target] = st;
                }
            }
        }
        // 多くの機能が触るデータを優先して、上限までに絞る
        var keep = dataStats.OrderByDescending(kv => kv.Value.Readers.Union(kv.Value.Writers).Count()).ThenByDescending(kv => kv.Value.Writers.Count).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(MaxData).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
        edges = [.. edges.Where(e => keep.Contains(e.Data)).OrderBy(e => e.Feature, StringComparer.Ordinal).ThenBy(e => e.Data, StringComparer.Ordinal)];
        var data = keep.OrderBy(k => k, StringComparer.Ordinal).Select(k => new MapData { Id = k, Name = DataName(k), Kind = "共有変数", Readers = dataStats[k].Readers.Count, Writers = dataStats[k].Writers.Count }).ToList();

        // 機能の層（機能どうしの呼び出し: 呼ばれない機能 = 0、呼び出し元の層 + 1。循環は打ち切る）
        var layer = Layers(features, funcs, graph);

        var mapFeatures = features.Select(f =>
        {
            var its = itemByFeature[f.Id].ToList();
            var openItems = its.Count(x => Open(x.Item.Status));
            var waiting = its.Any(x => x.Item.Status == ItemStatus.Waiting);
            var ts = talks.Where(t => t.Features.Contains(f.Id)).ToList();
            var openTalks = ts.Count(t => talkStatus[t.Id] is QStatus.Unanswered or QStatus.Proposed);
            var tests = snap.TestItems.Values.Where(t => t.Feature == f.Id && t.Status == RecordStatus.Active).ToList();
            var rep = graph is null ? null : ScopeInspect.Inspect(f, graph, disk);
            var ring = new List<MapRing>
            {
                new() { Key = "impl", Label = "実装", State = funcs[f.Id].Count > 0 || graph is null && f.Scope?.Entries.Count > 0 ? "ok" : rep?.AllNotAnalysed == true ? "unlinked" : "gap" },
                new() { Key = "tests", Label = "検査事項", State = tests.Count == 0 ? "unlinked" : tests.All(t => t.ExistingTests.Count > 0) ? "ok" : "partial" },
                new() { Key = "results", Label = "テスト結果", State = "unlinked" },
                new() { Key = "human", Label = "人の確認", State = tests.Count > 0 && tests.All(t => t.Verifications.Any(v => v.Result == VerifyResult.Pass)) ? "ok" : "unlinked" },
                new() { Key = "talk", Label = "協議", State = ts.Count == 0 ? "unlinked" : ts.Any(t => talkStatus[t.Id] == QStatus.Unanswered) ? "gap" : openTalks > 0 ? "partial" : "ok" },
            };
            var notes = ScopeNotes(rep, funcs[f.Id].Count);
            var health = ring.Any(r => r.State == "gap") || waiting ? "要対応" : openItems > 0 || ring.Any(r => r.State == "partial") ? "要確認" : "良好";
            return new MapFeature
            {
                Id = f.Id, Name = f.Name, Status = Jp.Name(f.Status), Functions = funcs[f.Id].Count, Entries = f.Scope?.Entries.Count ?? 0,
                Items = its.Count, OpenItems = openItems, Talks = ts.Count, OpenTalks = openTalks, Health = health, Ring = ring,
                PrimaryData = edges.Where(e => e.Feature == f.Id).OrderByDescending(e => (e.Access == "write" ? 3 : e.Access == "both" ? 3 : 2) * (e.Certainty == "確実" ? 2 : 1)).ThenByDescending(e => e.Weight).ThenBy(e => e.Data, StringComparer.Ordinal).FirstOrDefault()?.Data,
                Layer = layer.GetValueOrDefault(f.Id),
                ScopeNotes = [.. notes.Take(MaxScopeNotes)],
                ScopeMore = Math.Max(0, notes.Count - MaxScopeNotes),
                ScopeNotAnalysed = rep?.AllNotAnalysed == true,
            };
        }).ToList();

        return new MapResult
        {
            System = system, HasAnalysis = graph is not null, Root = root, Level = level,
            Features = mapFeatures, Data = data, Edges = edges, DataTotal = dataStats.Count,
            Items = [.. items.Select(x => new MapItem { Id = x.Item.Id, Cr = x.Cr.Id, Summary = x.Item.Summary, Status = Jp.Name(x.Item.Status), Kind = Jp.Name(x.Item.Kind), Feature = x.Feature })],
            Talks = talks,
            Crs = [.. snap.ChangeRequests.Values.OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => new MapCr
            {
                Id = c.Id, Title = c.Title, Status = Jp.Name(c.Status), Total = c.Items.Count, Done = c.Items.Count(i => i.Status is ItemStatus.Verified or ItemStatus.OutOfScope), Cleaned = c.Items.Count(i => i.Verified?.Method == VerifyMethod.Cleanup),
            })],
        };
    }

    const int MaxScopeNotes = 10;

    /// <summary>
    /// 右パネルに出す「範囲の指定と関数の食い違い」（spec 04 §4.6 [仮案-59]）: 当たらない含める指定 → 当たらない入口 →（0 件のとき）全部を外した「除く」指定。
    /// 関数が 0 件の機能には必ず 1 件以上の理由が付く（指定が 1 つも無ければ noScope）。
    /// </summary>
    static List<MapScopeNote> ScopeNotes(ScopeReport? rep, int functions)
    {
        if (rep is null) return [];
        static MapScopeNote Note(ScopeAnchorHit h, string reason) => new() { Label = h.Label, Reason = reason };
        var include = rep.AllNotAnalysed ? rep.Include.Where(h => h.Reason != ScopeReason.Hit) : rep.Misses;
        var notes = include.Select(h => Note(h, h.Reason switch { ScopeReason.NotAnalysed => "notAnalysed", ScopeReason.Missing => "missing", _ => "noHit" })).ToList();
        notes.AddRange(rep.EntryMisses.Select(h => Note(h, h.Reason == ScopeReason.Missing ? "entryMissing" : "entryNoHit")));
        if (functions == 0 && !rep.AllNotAnalysed) notes.AddRange(rep.Exclude.Where(h => h.Funcs > 0).Select(h => Note(h, "excluded")));
        if (functions == 0 && notes.Count == 0) notes.Add(new() { Label = "", Reason = "noScope" });
        return notes;
    }

    /// <summary>データの名前（Roslyn の記号 ID <c>F:Ns.Type.field</c> / <c>P:Ns.Type.Prop</c> から、型名.名前）。</summary>
    public static string DataName(string target)
    {
        var body = target.Length > 2 && target[1] == ':' ? target[2..] : target;
        var parts = body.Split('.');
        return string.Join('.', parts.TakeLast(2));
    }

    static Dictionary<string, int> Layers(List<Feature> features, Dictionary<string, HashSet<string>> funcs, AnalysisGraph? graph)
    {
        var res = features.ToDictionary(f => f.Id, _ => 0);
        if (graph is null) return res;
        var owner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in features) foreach (var fn in funcs[f.Id]) owner.TryAdd(fn, f.Id);
        var callers = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var c in graph.Calls)
            if (owner.TryGetValue(c.From, out var a) && owner.TryGetValue(c.To, out var b) && a != b)
                (callers.TryGetValue(b, out var s) ? s : callers[b] = new(StringComparer.Ordinal)).Add(a);
        for (var pass = 0; pass < features.Count; pass++)
        {
            var changed = false;
            foreach (var (callee, cs) in callers)
            {
                var want = cs.Max(x => res[x]) + 1;
                if (want > res[callee] && want <= features.Count) { res[callee] = want; changed = true; }
            }
            if (!changed) break;
        }
        return res;
    }
}
