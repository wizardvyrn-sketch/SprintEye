using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Index;

/// <summary>索引（SQLite）にある解析結果から、点検に要る部分（<see cref="AnalysisView"/>）を root ごとに取り出す。解析が無い root は含めない。</summary>
public static class SweepAnalysis
{
    public static Dictionary<string, AnalysisView> Load(LedgerIndex index, LedgerConfig cfg, LocalConfig? local = null)
    {
        var res = new Dictionary<string, AnalysisView>();
        foreach (var r in cfg.Roots)
        {
            if (index.GetAnalysisState(r.Name) is not { } st || index.LoadGraph(r.Name) is not { } g) continue;
            var hashes = new Dictionary<string, string>();
            foreach (var s in g.Symbols) hashes[s.Symbol] = s.Hash;
            var containers = new HashSet<string>(g.Symbols.Where(s => s.Container is not null).Select(s => s.Container!));
            var path = local is not null && local.Roots.TryGetValue(r.Name, out var lp) ? lp : r.Path;
            res[r.Name] = new AnalysisView(st.Tree, hashes, containers, g, Impact.RootDisk.Probe(path));
        }
        return res;
    }

    /// <summary>前回と今回の解析の違い（記号の追加・削除・本体の変化の件数）。</summary>
    public static (int Added, int Removed, int Changed) Diff(AnalysisView? before, AnalysisView after)
    {
        if (before is null) return (after.Hashes.Count, 0, 0);
        int added = after.Hashes.Keys.Count(k => !before.Hashes.ContainsKey(k));
        int removed = before.Hashes.Keys.Count(k => !after.Hashes.ContainsKey(k));
        int changed = after.Hashes.Count(kv => before.Hashes.TryGetValue(kv.Key, out var h) && h != kv.Value);
        return (added, removed, changed);
    }
}
