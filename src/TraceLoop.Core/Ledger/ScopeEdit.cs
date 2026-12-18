using System.Text.RegularExpressions;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Import;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>範囲の直し方（spec 04 §4.2 [仮案-60]）。指定の書き方: <c>src/Foo/</c>（フォルダ）、<c>src/Foo/Bar.cs</c>（ファイル）、<c>T:Ns.Type</c>（型）、<c>M:Ns.Type.Method(...)</c> など（関数）。</summary>
public sealed record ScopeEdit(IReadOnlyList<string> Include, IReadOnlyList<string> Exclude, IReadOnlyList<string> Remove);

/// <summary>範囲を直した結果。<see cref="Before"/>・<see cref="After"/> は解析があるときの関数の数。<see cref="Notes"/> は移した・変更なし、<see cref="Warnings"/> は当たらない指定など。</summary>
public sealed record ScopeEditResult(Feature Feature, int? Before, int? After, IReadOnlyList<string> Notes, IReadOnlyList<string> Warnings, IReadOnlyList<ScopeAnchorHit> Hits, bool Written);

public static class ScopeEditor
{
    static readonly Regex SymbolForm = new(@"^[A-Za-z]:[^\\/]", RegexOptions.Compiled);


    static string KeyOf(Anchor a) => (a.Symbol is null ? (a.File.EndsWith('/') ? "d:" : "f:") : "s:") + (a.Symbol ?? a.File);

    /// <summary>指定の文字列を範囲の指定にする。型・関数は解析で見つけたファイルを使う（見つからなければ断る: ファイルが分からないと台帳に書けない）。</summary>
    public static Anchor Parse(string raw, string rootName, AnalysisGraph? graph)
    {
        var t = raw.Trim();
        if (t.Length == 0) throw new LedgerRequestException("範囲の指定が空です");
        if (SymbolForm.IsMatch(t))
        {
            var isType = t.StartsWith("T:", StringComparison.Ordinal);
            if (graph is null) throw new LedgerRequestException($"型・関数の指定には解析結果が要ります（先に `trace scan --reverse`）: {t}");
            var hit = FeatureCandidates.Functions(graph).FirstOrDefault(s => isType ? s.Container == t : s.Symbol == t);
            if (hit is null) throw new LedgerRequestException($"解析に見つからない記号です（綴りと、解析が新しいかを確かめてください）: {t}");
            return new Anchor { Root = rootName, File = hit.File, Kind = isType ? AnchorKind.Type : AnchorKind.Function, Symbol = t, Hash = isType ? null : hit.Hash };
        }
        var p = ImportPackageReader.NormalizePath(t, out var problem);
        if (p is null) throw new LedgerRequestException($"{problem}（{raw}）");
        return p.EndsWith('/') ? new Anchor { Root = rootName, File = p, Kind = AnchorKind.Other } : new Anchor { Root = rootName, File = p, Kind = AnchorKind.File };
    }

    /// <summary>純粋な計算: 範囲を直した機能と、結果の説明を返す（書かない）。断る場合は <see cref="LedgerRequestException"/>。</summary>
    public static (Feature Next, ScopeEditResult Result) Apply(Feature f, ScopeEdit edit, string rootName, AnalysisGraph? graph, Func<string, bool, DiskState>? disk)
    {
        if (f.Status != RecordStatus.Active) throw new LedgerRequestException($"{f.Id} は{Jp.Name(f.Status)}の機能です（有効な機能だけ範囲を直せます）");
        var scope = f.Scope ?? new Scope([], [], []);
        var inc = scope.Include.ToList();
        var exc = scope.Exclude.ToList();
        var notes = new List<string>();
        var changed = false;

        foreach (var raw in edit.Include)
        {
            var a = Parse(raw, rootName, graph); var k = KeyOf(a);
            if (inc.Any(x => KeyOf(x) == k)) { notes.Add($"変更なし（すでに含める）: {raw.Trim()}"); continue; }
            var j = exc.FindIndex(x => KeyOf(x) == k);
            if (j >= 0) { exc.RemoveAt(j); notes.Add($"除くから外して含めるへ移しました: {raw.Trim()}"); }
            inc.Add(a); changed = true;
        }
        foreach (var raw in edit.Exclude)
        {
            var a = Parse(raw, rootName, graph); var k = KeyOf(a);
            if (exc.Any(x => KeyOf(x) == k)) { notes.Add($"変更なし（すでに除く）: {raw.Trim()}"); continue; }
            var j = inc.FindIndex(x => KeyOf(x) == k);
            if (j >= 0) { inc.RemoveAt(j); notes.Add($"含めるから外して除くへ移しました: {raw.Trim()}"); }
            exc.Add(a); changed = true;
        }
        foreach (var raw in edit.Remove)
        {
            // 取り除く指定は解析に無くてもよい（見つからなくなった古い指定を外すため）。型・関数は記号そのもので探す
            var t = raw.Trim();
            string k;
            if (SymbolForm.IsMatch(t)) k = "s:" + t;
            else
            {
                var p = ImportPackageReader.NormalizePath(t, out var problem) ?? throw new LedgerRequestException($"{problem}（{raw}）");
                k = (p.EndsWith('/') ? "d:" : "f:") + p;
            }
            var ij = inc.FindIndex(x => KeyOf(x) == k);
            var ej = exc.FindIndex(x => KeyOf(x) == k);
            if (ij >= 0) { inc.RemoveAt(ij); changed = true; }
            else if (ej >= 0) { exc.RemoveAt(ej); changed = true; }
            else if (scope.Entries.Any(e => e.Anchor.Symbol is not null && "s:" + e.Anchor.Symbol == k))
                throw new LedgerRequestException($"入口は逆解析の確定の結果なので、この操作では外せません: {t}");
            else throw new LedgerRequestException($"範囲にその指定がありません: {t}");
        }
        if (!changed) throw new LedgerRequestException("変更がありません（指定はすでに範囲のとおりです）");

        var nextScope = new Scope(scope.Entries, inc, exc);
        var next = f with { Scope = nextScope };
        int? before = graph is null ? null : FeatureCandidates.Resolve(f, graph).Count;
        int? after = graph is null ? null : FeatureCandidates.Resolve(next, graph).Count;
        var warnings = new List<string>();
        var hits = new List<ScopeAnchorHit>();
        if (graph is null) warnings.Add("解析結果が無いので、関数の数は出せません（当たるかどうかも確かめていません）");
        else
        {
            var rep = ScopeInspect.Inspect(next, graph, disk);
            hits.AddRange(rep.Include); hits.AddRange(rep.Exclude);
            foreach (var h in rep.Include.Where(h => h.Reason != ScopeReason.Hit))
                warnings.Add($"含める指定がどの関数にも当たりません（{ReasonText(h.Reason)}）: {h.Label}");
            foreach (var h in rep.Exclude.Where(h => h.Funcs == 0))
                warnings.Add($"除く指定が何も除いていません: {h.Label}");
            foreach (var h in rep.EntryMisses)
                warnings.Add($"入口が解析に当たりません（{(h.Reason == ScopeReason.Missing ? "ファイルがディスクに見つからない" : "改名・削除の可能性")}）: {h.Label}");
            if (after == 0) warnings.Add(rep.AllNotAnalysed ? "範囲は C# 以外のファイルだけです（解析の対象外）" : "直したあと、機能の関数が 0 件です（地図で「実装: 抜け」になります）");
        }
        return (next, new ScopeEditResult(next, before, after, notes, warnings, hits, false));
    }

    public static string ReasonText(ScopeReason r) => r switch
    {
        ScopeReason.Hit => "当たる",
        ScopeReason.NotAnalysed => "解析の対象外（C# 以外）",
        ScopeReason.Missing => "ディスクに見つからない",
        _ => "当たらない（解析に該当する関数が無い）",
    };
}

public static class FeatureScopeOps
{
    /// <summary>範囲を直して書く（1 回 = 1 トランザクション）。履歴には件数の要約だけを残す（指定の文は入れない）。</summary>
    public static ScopeEditResult Set(LedgerSession session, string id, ScopeEdit edit, string rootName, AnalysisGraph? graph, Func<string, bool, DiskState>? disk = null) =>
        session.Run(LogOpType.FeatureScope, (snap, ctx) =>
        {
            if (!snap.Features.TryGetValue(id, out var f)) throw new LedgerRequestException($"機能が台帳にありません: {id}");
            var (next0, res) = ScopeEditor.Apply(f, edit, rootName, graph, disk);
            var before = f.Scope ?? new Scope([], [], []);
            var next = next0 with
            {
                Updated = ctx.Stamp,
                History = [.. f.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "scope", From = $"含める {before.Include.Count}・除く {before.Exclude.Count}", To = $"含める {next0.Scope!.Include.Count}・除く {next0.Scope.Exclude.Count}", Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}" }],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, res with { Feature = next, Written = true });
        });
}
