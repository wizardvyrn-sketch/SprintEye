using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Impact;

/// <summary>ディスクの上の様子（理由の判定用）。Core はディスクを読まず、呼び出し側（CLI・画面）が渡す。</summary>
public enum DiskState { Missing, OnlyNonCs, HasCs, Unknown }

/// <summary>範囲の指定が関数に当たらない理由（spec 04 §4.6 [仮案-59]）。</summary>
public enum ScopeReason { Hit, NotAnalysed, Missing, NoHit }

/// <summary>範囲の指定 1 件の判定。<see cref="Label"/> は表示名（ファイル・フォルダのパス、または記号）。</summary>
public sealed record ScopeAnchorHit(Anchor Anchor, bool Exclude, string Label, int Funcs, ScopeReason Reason);

/// <summary>機能 1 件の範囲の判定。<see cref="FuncCount"/> は <see cref="FeatureCandidates.Resolve"/> と同じ数。</summary>
public sealed record ScopeReport(IReadOnlyList<ScopeAnchorHit> Entries, IReadOnlyList<ScopeAnchorHit> Include, IReadOnlyList<ScopeAnchorHit> Exclude, int FuncCount, bool AllNotAnalysed)
{
    public IEnumerable<ScopeAnchorHit> Misses => Include.Where(h => h.Reason is ScopeReason.Missing or ScopeReason.NoHit);

    /// <summary>解析に当たらない入口（改名・削除など）。入口は関数を指すので、種類を問わず当たらなければ数える。</summary>
    public IEnumerable<ScopeAnchorHit> EntryMisses => Entries.Where(h => h.Reason != ScopeReason.Hit);
}

public static class ScopeInspect
{
    public static bool IsPathAnchor(Anchor a) => a.Kind == AnchorKind.File || (a.Kind == AnchorKind.Other && a.Symbol is null && a.File.EndsWith('/'));

    public static string LabelOf(Anchor a) => a.Symbol ?? a.File;

    /// <summary>指定の判定。<paramref name="disk"/> は (root からの相対パス, フォルダか) → ディスクの様子。省略・Unknown のときは「当たらない」にする（黙って対象外にしない）。</summary>
    public static ScopeAnchorHit Judge(Anchor a, bool exclude, IReadOnlyList<AnalysisSymbol> funcs, Func<string, bool, DiskState>? disk)
    {
        var n = funcs.Count(s => FeatureCandidates.AnchorHits(a, s));
        if (n > 0) return new ScopeAnchorHit(a, exclude, LabelOf(a), n, ScopeReason.Hit);
        var reason = ScopeReason.NoHit;
        if (IsPathAnchor(a))
        {
            var folder = a.File.EndsWith('/');
            if (!folder && !a.File.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) reason = ScopeReason.NotAnalysed;
            else
                switch (disk?.Invoke(a.File, folder) ?? DiskState.Unknown)
                {
                    case DiskState.Missing: reason = ScopeReason.Missing; break;
                    case DiskState.OnlyNonCs: reason = ScopeReason.NotAnalysed; break;
                }
        }
        return new ScopeAnchorHit(a, exclude, LabelOf(a), 0, reason);
    }

    /// <summary>入口 1 件の判定。当たりは <see cref="FeatureCandidates.Resolve"/> と同じ（記号の一致）。</summary>
    static ScopeAnchorHit JudgeEntry(Anchor a, HashSet<string> symbols, Func<string, bool, DiskState>? disk)
    {
        if (a.Symbol is { } sym && symbols.Contains(sym)) return new ScopeAnchorHit(a, false, LabelOf(a), 1, ScopeReason.Hit);
        var missing = disk?.Invoke(a.File, false) == DiskState.Missing;
        return new ScopeAnchorHit(a, false, LabelOf(a), 0, missing ? ScopeReason.Missing : ScopeReason.NoHit);
    }

    public static ScopeReport Inspect(Feature f, AnalysisGraph g, Func<string, bool, DiskState>? disk = null)
    {
        var funcs = FeatureCandidates.Functions(g);
        var symbols = funcs.Select(s => s.Symbol).ToHashSet(StringComparer.Ordinal);
        var ent = (f.Scope?.Entries ?? []).Select(e => JudgeEntry(e.Anchor, symbols, disk)).ToList();
        var inc = (f.Scope?.Include ?? []).Select(a => Judge(a, false, funcs, disk)).ToList();
        var exc = (f.Scope?.Exclude ?? []).Select(a => Judge(a, true, funcs, disk)).ToList();
        var count = FeatureCandidates.Resolve(f, g).Count;
        var entries = f.Scope?.Entries.Count ?? 0;
        // 範囲の全部が C# 以外 = 「抜け」ではなく「解析の対象外」。入口が 1 つでもあれば入口は C# の関数なので当てはまらない
        var all = count == 0 && entries == 0 && inc.Count > 0 && inc.All(h => h.Reason == ScopeReason.NotAnalysed);
        return new ScopeReport(ent, inc, exc, count, all);
    }

    /// <summary>機能どうしで同じ関数を範囲に持つ組（重なり）。関数 → 機能の表を 1 回作るので、機能数 × 関数数の総当たりにならない。</summary>
    public static IReadOnlyList<(string A, string B, int Shared)> Overlaps(IEnumerable<Feature> features, AnalysisGraph g)
    {
        var owners = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var f in features)
            foreach (var s in FeatureCandidates.Resolve(f, g))
                (owners.TryGetValue(s, out var l) ? l : owners[s] = []).Add(f.Id);
        var pairs = new Dictionary<(string, string), int>();
        foreach (var l in owners.Values)
        {
            if (l.Count < 2) continue;
            var ids = l.Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            for (var i = 0; i < ids.Count; i++)
                for (var j = i + 1; j < ids.Count; j++)
                    pairs[(ids[i], ids[j])] = pairs.GetValueOrDefault((ids[i], ids[j])) + 1;
        }
        return [.. pairs.OrderBy(p => p.Key.Item1, StringComparer.Ordinal).ThenBy(p => p.Key.Item2, StringComparer.Ordinal).Select(p => (p.Key.Item1, p.Key.Item2, p.Value))];
    }
}

/// <summary>root のソースの場所から、範囲の指定のディスクの様子を調べる（読むだけ。ファイルの中身は読まない）。</summary>
public static class RootDisk
{
    public static Func<string, bool, DiskState>? Probe(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath)) return null;
        return (rel, folder) =>
        {
            try
            {
                var abs = Path.Combine(rootPath, rel.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
                if (!folder) return File.Exists(abs) ? (abs.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? DiskState.HasCs : DiskState.OnlyNonCs) : DiskState.Missing;
                if (!Directory.Exists(abs)) return DiskState.Missing;
                var any = false;
                foreach (var f in Directory.EnumerateFiles(abs, "*", SearchOption.AllDirectories))
                {
                    any = true;
                    if (f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return DiskState.HasCs;
                }
                return any ? DiskState.OnlyNonCs : DiskState.Unknown;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return DiskState.Unknown; }
        };
    }
}
