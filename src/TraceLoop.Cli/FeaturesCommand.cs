using System.Text.RegularExpressions;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace features</c>: 逆解析の結果から機能候補を出し（propose）、人が名前を付けて機能 F として確定し（accept。複数の候補を 1 つに結合できる）、
/// 一覧し（list）、名前を付け直す（rename）（spec 04 §4.2 手順 3・4）。自動で作るのは下書きまで。出力には関数名が入る（端末だけ）。
/// </summary>
static class FeaturesCommand
{
    // ---- 共通: 解析結果と台帳を読む ----
    static bool Load(string? ledgerFlag, string? rootOpt, CmdCtx c, out string dir, out LedgerSnapshot snap, out string rootName, out AnalysisGraph graph, out int code)
    {
        dir = ""; snap = null!; rootName = ""; graph = null!; code = TraceApp.Ok;
        var (d, rc) = Commands.Open(ledgerFlag, c);
        if (d is null) { code = rc; return false; }
        dir = d;
        snap = LedgerStore.Load(dir);
        if (snap.Config is not { } cfg) { c.Err.WriteLine("E_LEDGER_INVALID: ledger.yml を読めません（`trace check` で原因を確認してください）"); code = TraceApp.Usage; return false; }
        var index = new LedgerIndex(dir);
        var root = rootOpt is not null ? cfg.Roots.FirstOrDefault(x => x.Name == rootOpt) : cfg.Roots.FirstOrDefault(x => index.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault();
        if (root is null) { c.Err.WriteLine($"E_NOT_FOUND: root が見つかりません（{rootOpt}）"); code = TraceApp.Usage; return false; }
        if (index.LoadGraph(root.Name) is not { } g)
        {
            c.Err.WriteLine($"E_NOT_FOUND: root {root.Name} の解析結果がありません。先に `trace scan --reverse` を実行してください");
            code = TraceApp.CheckFailed; return false;
        }
        rootName = root.Name; graph = g;
        return true;
    }

    // ---- trace features propose ----
    public static int Propose(string? ledgerFlag, string? rootOpt, int min, bool all, CmdCtx c)
    {
        if (!Load(ledgerFlag, rootOpt, c, out _, out var snap, out var rootName, out var graph, out var code)) return code;
        var cands = FeatureCandidates.Propose(graph);
        var accepted = FeatureOps.AcceptedKeys(snap);
        var covered = FeatureOps.CoveredCandidates(snap, graph, cands);
        var shown = cands.Select((x, i) => (x, n: i + 1)).Where(t => t.x.Members.Count >= min && (all || !accepted.ContainsKey(t.x.Key))).ToList();
        var done = cands.Count(x => accepted.ContainsKey(x.Key));
        c.Out.WriteLine($"機能候補 root {rootName}: 候補 {cands.Count} 件（関数 {cands.Sum(x => x.Members.Count)} 件）／確定済み {done} 件／未確定 {cands.Count - done} 件");
        c.Out.WriteLine("  まとめ方: 型ごと。25 関数以上の型だけ入口の近さで分ける（共有関数は「共通」に外す）。候補は下書きで、機能の名前と境界は人が決めます");
        foreach (var (x, n) in shown)
        {
            var mark = accepted.TryGetValue(x.Key, out var fid) ? $"確定済み {fid}" : covered.TryGetValue(x.Key, out var cv) ? $"未確定・{cv.Feature} の範囲に {cv.Ratio:P0} 含まれる" : "未確定";
            c.Out.WriteLine($"{n,4}. [{mark}] {x.SuggestedName}  関数 {x.Members.Count}・入口 {x.Entries.Count}・ファイル {x.Files.Count}");
            if (x.Entries.Count > 0) c.Out.WriteLine("        入口: " + string.Join(" / ", x.Entries.Take(3).Select(e => $"{ImpactEngine.ShortName(e.Symbol.Symbol)}（{Jp.Name(e.Kind)}）")) + (x.Entries.Count > 3 ? $" ほか {x.Entries.Count - 3}" : ""));
        }
        c.Out.WriteLine($"確定するには `trace features accept --cand 1,3 --name \"機能名\"`（複数の番号は 1 つの機能に結合）。--min N で小さい候補を隠し、--all で確定済みも出します");
        return TraceApp.Ok;
    }

    public sealed record AcceptOptions(IReadOnlyList<string> Cand, string? Name, string? Summary, string? Root);

    // ---- trace features accept ----
    public static int Accept(string? ledgerFlag, AcceptOptions o, CmdCtx c)
    {
        if (!Load(ledgerFlag, o.Root, c, out var dir, out var snap, out var rootName, out var graph, out var code)) return code;
        if (string.IsNullOrWhiteSpace(o.Name)) { c.Err.WriteLine("E_BAD_REQUEST: 機能の名前を --name で付けてください（機能の名前は人が決めます）"); return TraceApp.Usage; }
        var nums = new List<int>();
        foreach (var part in o.Cand.SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var m = Regex.Match(part, @"^(\d+)(?:-(\d+))?$");
            if (!m.Success) { c.Err.WriteLine($"E_BAD_REQUEST: 候補の番号の書き方が正しくありません: {part}（例 1,3,5-8）"); return TraceApp.Usage; }
            var a = int.Parse(m.Groups[1].Value); var b = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : a;
            if (b < a || b - a > 200) { c.Err.WriteLine($"E_BAD_REQUEST: 候補の番号の書き方が正しくありません: {part}"); return TraceApp.Usage; }
            nums.AddRange(Enumerable.Range(a, b - a + 1));
        }
        if (nums.Count == 0) { c.Err.WriteLine("E_BAD_REQUEST: 確定する候補を --cand で指定してください（番号は `trace features propose` の表示）"); return TraceApp.Usage; }
        var cands = FeatureCandidates.Propose(graph);
        var drafts = new List<FeatureOps.Draft>();
        foreach (var n in nums.Distinct())
        {
            if (n < 1 || n > cands.Count) { c.Err.WriteLine($"E_NOT_FOUND: 候補 {n} はありません（1〜{cands.Count}）。解析をやり直した場合は `trace features propose` で番号を確かめてください"); return TraceApp.Usage; }
            var x = cands[n - 1];
            drafts.Add(FeatureOps.DraftOf(x, rootName));
        }
        try
        {
            var f = FeatureOps.Accept(c.Session(dir), o.Name, o.Summary, drafts);
            c.Out.WriteLine($"確定しました: {f.Id}「{f.Name}」（候補 {drafts.Count} 件・入口 {f.Scope!.Entries.Count}）  ファイル: features/{f.Id}.yml");
            c.Out.WriteLine($"  洗い出しの起点に使えます: `trace impact --feature {f.Id}`、`trace cr new \"…\" --from {f.Id}`");
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }

    }

    // ---- trace features list ----
    public static int List(string? ledgerFlag, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        c.Out.WriteLine($"機能 {snap.Features.Count} 件");
        foreach (var f in snap.Features.Values.OrderBy(f => f.Id, StringComparer.Ordinal))
            c.Out.WriteLine($"{f.Id} [{Jp.Name(f.Status)}] {f.Name}  入口 {f.Scope?.Entries.Count ?? 0}・含める {f.Scope?.Include.Count ?? 0}・外す {f.Scope?.Exclude.Count ?? 0}" + (f.Origin is { Kind: OriginKind.Reverse } ? "（逆解析）" : ""));
        return TraceApp.Ok;
    }

    public sealed record ScopeOptions(string Id, IReadOnlyList<string> Include, IReadOnlyList<string> Exclude, IReadOnlyList<string> Remove, string? Root, bool DryRun);

    // ---- trace features scope ----
    // 範囲（含める・除く）を直す。解析結果が無くても書ける（関数の数が出せない旨を言う）。直す前に、関数の数の今 → 後と、当たらない指定を見せる。
    public static int Scope(string? ledgerFlag, ScopeOptions o, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        if (snap.Config is not { } cfg) { c.Err.WriteLine("E_LEDGER_INVALID: ledger.yml を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }
        if (o.Include.Count + o.Exclude.Count + o.Remove.Count == 0) { c.Err.WriteLine("E_BAD_REQUEST: --include / --exclude / --remove のどれかで、直す指定を書いてください"); return TraceApp.Usage; }
        var index = new LedgerIndex(dir);
        var root = o.Root is not null ? cfg.Roots.FirstOrDefault(x => x.Name == o.Root) : cfg.Roots.FirstOrDefault(x => index.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault();
        if (root is null) { c.Err.WriteLine($"E_NOT_FOUND: root が見つかりません（{o.Root}）"); return TraceApp.Usage; }
        var graph = index.GetAnalysisState(root.Name) is not null ? index.LoadGraph(root.Name) : null;
        var path = snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path;
        var disk = RootDisk.Probe(path);
        var edit = new ScopeEdit(o.Include, o.Exclude, o.Remove);
        try
        {
            ScopeEditResult res;
            if (o.DryRun)
            {
                if (!snap.Features.TryGetValue(o.Id, out var f)) throw new LedgerRequestException($"機能が台帳にありません: {o.Id}");
                res = ScopeEditor.Apply(f, edit, root.Name, graph, disk).Result;
            }
            else res = FeatureScopeOps.Set(c.Session(dir), o.Id, edit, root.Name, graph, disk);
            var sc = res.Feature.Scope!;
            c.Out.WriteLine($"{(o.DryRun ? "（書きません）" : "範囲を直しました: ")}{res.Feature.Id}「{res.Feature.Name}」 含める {sc.Include.Count}・除く {sc.Exclude.Count}" + (res.Before is { } b && res.After is { } a ? $"  関数 {b} → {a}（{(a - b >= 0 ? "+" : "−")}{Math.Abs(a - b)}）" : ""));
            foreach (var n in res.Notes) c.Out.WriteLine("  " + n);
            foreach (var h in res.Hits) c.Out.WriteLine($"  {(h.Exclude ? "除く  " : "含める")} {h.Label}: {(h.Reason == ScopeReason.Hit ? $"関数 {h.Funcs}" : ScopeEditor.ReasonText(h.Reason))}");
            foreach (var w in res.Warnings) c.Out.WriteLine("  ⚠ " + w);
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    // ---- trace features rename ----
    public static int Rename(string? ledgerFlag, string id, string name, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        try
        {
            var f = FeatureOps.Rename(c.Session(dir), id, name);
            c.Out.WriteLine($"名前を付け直しました: {f.Id}「{f.Name}」");
            return TraceApp.Ok;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }
}
