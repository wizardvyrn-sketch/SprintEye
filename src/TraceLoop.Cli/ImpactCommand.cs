using System.Diagnostics;
using System.Text.Json;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace impact</c>: 起点（キーワード・関数・ファイル）から、変更の影響を受けそうな関数を順位づけて、予算の件数だけ候補に出す（spec 04 §4.3）。
/// 解析の結果は <c>trace scan --reverse</c> が索引に保存したもの。候補は下書きで、対象かどうかは人が決める。出力には関数名が入る（端末だけ。ログには件数のみ）。
/// </summary>
static class ImpactCommand
{
    public sealed record Options(string? Root, IReadOnlyList<string> Keywords, IReadOnlyList<string> Functions, IReadOnlyList<string> Files,
        int Top, bool Explain, bool Comments, bool NoCochange, string? At, bool Json, string? AnalysisFile, string? Repo, string? Cr = null, string? Suggest = null, IReadOnlyList<string>? Features = null, IReadOnlyList<string>? Siblings = null, bool WithTests = false);

    static readonly Dictionary<string, string> Label = new()
    {
        ["name"] = "名前に起点の語", ["body"] = "本文に起点の語", ["graph"] = "呼び出しの距離", ["tp"] = "起点と同じ型", ["fl"] = "起点と同じファイル",
        ["data"] = "共有するデータ", ["types"] = "共有する型", ["hub"] = "多くから呼ばれる（減点）", ["wire"] = "配線の規則（入口）", ["cc"] = "過去に一緒に変わったファイル",
    };
    static readonly string[] Order = ["name", "body", "graph", "tp", "fl", "data", "types", "wire", "cc", "hub"];

    public static int Run(string? ledgerFlag, Options o, CmdCtx c)
    {
        var sw = Stopwatch.StartNew();
        var start = new ImpactStart(Split(o.Keywords), Split(o.Functions), Split(o.Files));
        var featureIds = Split(o.Features ?? []);
        var siblings = Split(o.Siblings ?? []);
        if (start.IsEmpty && featureIds.Count == 0 && siblings.Count == 0 && o.Cr is null && o.Suggest is null) { c.Err.WriteLine("E_BAD_REQUEST: 起点を --keyword（語）・--fn（関数名の一部）・--file（パスの一部）・--feature（機能の ID）・--sibling（既存の種類の名前）のどれかで指定してください"); return TraceApp.Usage; }
        if (siblings.Count > 0 && o.Cr is not null) { c.Err.WriteLine("E_BAD_REQUEST: --sibling の起点は変更要求への記録にまだ対応していません（候補を見て、--fn で関数を起点に記録してください）"); return TraceApp.Usage; }
        if (siblings.FirstOrDefault(w => w.Length < 2) is { } shortWord) { c.Err.WriteLine($"E_BAD_REQUEST: --sibling の語は 2 文字以上にしてください（{shortWord}）"); return TraceApp.Usage; }

        // ---- 解析結果を読む ----
        AnalysisGraph graph; string rootName; string? rootDir; string level;
        string? ledgerDir = null; LedgerIndex? idx = null; AnalysisState? state = null; LedgerSnapshot? ledgerSnap = null;
        if (o.AnalysisFile is not null)
        {
            var r = AnalysisResult.FromJson(File.ReadAllText(Path.GetFullPath(o.AnalysisFile, c.Cwd)));
            graph = new AnalysisGraph(r.Symbols, r.Entries, r.Calls, r.Data, r.Branches);
            rootName = r.Source.Root; rootDir = o.Repo is null ? null : Path.GetFullPath(o.Repo, c.Cwd); level = r.Input.Level;
        }
        else
        {
            var (dir, code) = Commands.Open(ledgerFlag, c);
            if (dir is null) return code;
            var snap = LedgerStore.Load(dir);
            if (snap.Config is not { } cfg) { c.Err.WriteLine("E_LEDGER_INVALID: ledger.yml を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }
            var index = new LedgerIndex(dir);
            var root = o.Root is not null ? cfg.Roots.FirstOrDefault(x => x.Name == o.Root) : cfg.Roots.FirstOrDefault(x => index.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault();
            if (root is null) { c.Err.WriteLine($"E_NOT_FOUND: root が見つかりません（{o.Root}）"); return TraceApp.Usage; }
            var st = index.GetAnalysisState(root.Name);
            if (st is null || index.LoadGraph(root.Name) is not { } g)
            {
                c.Err.WriteLine($"E_NOT_FOUND: root {root.Name} の解析結果がありません。先に `trace scan --reverse` を実行してください");
                c.Log.Write(new ImpactDoneEvent(LogRootName.From(root.Name), 0, 0, 0, 0, sw.ElapsedMilliseconds, LogOutcome.Error));
                return TraceApp.CheckFailed;
            }
            graph = g; rootName = root.Name; level = st.Level; ledgerDir = dir; idx = index; state = st; ledgerSnap = snap;
            rootDir = snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path;
        }

        // ---- 起点の提案（--suggest）: 依頼文から語を提案して終わる。起点には自動で入れない（採用は人。spec 04 §4.3）----
        if (o.Suggest is not null)
        {
            var (proposed, cands, nomatch, broad) = StartAdvisor.Propose(graph, o.Suggest);
            c.Out.WriteLine($"起点の提案 root {rootName}: 依頼文から語 {cands} 個 → 提案 {proposed.Count} 語（合う関数が 1〜{StartAdvisor.TooBroad} 件の語。少ない順）。合わない {nomatch}・広すぎる {broad}");
            foreach (var h in proposed) c.Out.WriteLine($"  {h.Word,-24} 合う関数 {h.Total,3} 件（名前 {h.NameHits}・本文 {h.BodyHits}）  例: {string.Join(" / ", h.Samples)}");
            if (proposed.Count == 0) c.Out.WriteLine("  提案できる語がありません。人が語・関数・ファイルを選んでください（`--fn` / `--file` で直接指定もできます）");
            c.Out.WriteLine("  ※ 提案は下書きです。起点には自動で入りません。使う語を選んで `trace impact -k 語,語` を実行してください（目安は 3〜8 件）");
            c.Log.Write(new ImpactDoneEvent(LogRootName.From(rootName), graph.Symbols.Count, proposed.Count, 0, 0, sw.ElapsedMilliseconds, LogOutcome.Ok));
            return TraceApp.Ok;
        }

        // ---- 機能・変更要求の起点（確定した機能の範囲を起点に使う。--cr だけなら変更要求に記録した起点）----
        List<StartSpec>? persistStarts = null;
        try { start = ImpactRunner.ResolveStarts(ledgerSnap, graph, start, featureIds, o.Cr, out persistStarts); }
        catch (ImpactRunException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }

        // ---- 種類の起点（0.84A）: 既存の種類を値として扱う関数を、本文を読んで起点に足す ----
        List<SiblingHit> sibHits = [];
        if (siblings.Count > 0)
        {
            if (rootDir is null) { c.Err.WriteLine("E_BAD_REQUEST: --sibling は関数の本文を読みます。--analysis のときは --repo でソースの場所を指定してください"); return TraceApp.Usage; }
            try { sibHits = SiblingStarts.Find(graph, rootDir, siblings); }
            catch (IOException e) { c.Err.WriteLine($"E_NOT_FOUND: {e.Message}"); return TraceApp.CheckFailed; }
            start = start with { Exact = start.ExactSymbols.Concat(sibHits.SelectMany(h => h.Symbols)).Distinct(StringComparer.Ordinal).ToList() };
        }

        // ---- 順位づけ ----
        var cochange = ImpactRunner.Cochange(graph, rootDir, new ImpactRunOptions(o.Comments, o.NoCochange, o.At), out var ccNoteOf);
        var res = ImpactEngine.Rank(graph, start, null, cochange, o.Comments, o.WithTests);
        c.Log.Write(new ImpactDoneEvent(LogRootName.From(rootName), res.Total, res.AllStarts, res.Budget, 0, sw.ElapsedMilliseconds, res.AllStarts == 0 ? LogOutcome.Error : LogOutcome.Ok));

        if (res.AllStarts == 0)
        {
            c.Err.WriteLine("E_NOT_FOUND: 起点に合う関数がありません。語を変える・--comments でコメントも探す・--fn / --file で直接指定する、を試してください");
            return TraceApp.CheckFailed;
        }
        var shown = o.Top > 0 ? res.Ranked.Take(o.Top).ToList() : res.Candidates.ToList();

        // ---- 変更要求への記録（--cr）----
        string? recorded = null;
        if (o.Cr is not null)
        {
            if (ledgerDir is null || idx is null || state is null) { c.Err.WriteLine("E_BAD_REQUEST: --cr は台帳の解析結果を使うときだけ指定できます（--analysis とは併用できません）"); return TraceApp.Usage; }
            var rc = Record(c, o, ledgerDir, idx, state, graph, start, res, rootName, featureIds, persistStarts, out recorded);
            if (rc != TraceApp.Ok) return rc;
        }

        if (o.Json)
        {
            var arr = shown.Select(x => new { rank = x.Rank, score = Math.Round(x.Score, 3), symbol = x.Symbol.Symbol, file = x.Symbol.File, in_budget = x.InBudget, is_test = x.IsTest,
                contributions = x.Contributions.ToDictionary(kv => kv.Key, kv => Math.Round(kv.Value, 3)) });
            c.Out.WriteLine(JsonSerializer.Serialize(new { root = rootName, total = res.Total, budget = res.Budget, starts = res.AllStarts, candidates = arr },
                new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return TraceApp.Ok;
        }

        c.Out.WriteLine($"洗い出し root {rootName}: 関数 {res.Total} 件 / 起点 {res.AllStarts} 件（名前に合う {res.NameStarts}・本文まで広げて {res.AllStarts}）/ 予算 {res.Budget} 件（全体の 20% かつ 60 件以下{(res.Ranked.Any(x => x.IsTest) && !o.WithTests ? "。テストの関数は別の欄" : "")}）");
        foreach (var h in sibHits)
            c.Out.WriteLine(h.Symbols.Count == 0 ? $"  種類の起点「{h.Word}」: 値として扱う関数が見つからない（文字列の定数 \"{h.Word}\" も、呼び出しでない名前 {h.Word} も無い）"
                : $"  種類の起点「{h.Word}」: 値として扱う関数 {h.Symbols.Count} 件（文字列の定数 {h.ByLiteral}・欄や値の名前 {h.ByMember}）。新しい種類を足すなら、これらに足し忘れが無いか見る");
        var wordHits = start.Keywords.Select(k => StartAdvisor.Hits(graph, k)).ToList();
        if (wordHits.Count > 0) c.Out.WriteLine("  語ごとの合う関数: " + string.Join(" / ", wordHits.Select(h => $"{h.Word} {h.Total}")));
        foreach (var h in wordHits.Where(h => h.Total > StartAdvisor.TooBroad)) c.Out.WriteLine($"  警告: 「{h.Word}」は {h.Total} 件の関数に合い、広すぎて絞れません（{StartAdvisor.TooBroad} 件以下の語がよい）"
            + (StartAdvisor.Narrower(graph, h) is { Count: > 0 } nw ? $"。この語に合う型の名前なら: {string.Join(" / ", nw.Select(x => $"{x.Word} {x.Total}"))}" : ""));
        if (wordHits.Any(h => h.Total > StartAdvisor.TooBroad))
            c.Out.WriteLine("  絞り方: 上の型の名前に替える・依頼文から語を選ぶ（`--suggest \"依頼文\"`）・関数を直接指定する（`--fn 型.関数`）・既存の種類と同じ所を変えるなら `--sibling 種類の名前`");
        var nStarts = start.Keywords.Count + start.Functions.Count + start.Files.Count;
        if (nStarts >= StartAdvisor.WarnAt) c.Out.WriteLine($"  警告: 起点が {nStarts} 件あります。3〜{StartAdvisor.RecommendedMax} 件が目安で、{StartAdvisor.WarnAt} 件以上は網羅が下がります");
        c.Out.WriteLine($"  {ccNoteOf()}。起点のファイル {res.StartFiles.Count} 件。境界（{res.Budget} 位）のスコア {res.CutScore:0.0}");
        if (level != AnalysisResult.Good) c.Out.WriteLine($"  警告: 解析の入力の品質が「{level}」です。候補に取りこぼしが出る可能性があります（`trace scan --reverse` の表示を確認）");
        c.Out.WriteLine("  ※ 候補は下書きです。対象かどうかは人が決めます");
        if (recorded is not null) c.Out.WriteLine(recorded);
        foreach (var x in shown)
        {
            var mark = x.InBudget ? "候補" : x.IsTest ? "テスト" : "圏外";
            c.Out.WriteLine($"{x.Rank,4} 位 {x.Score,6:0.0} {mark} {ImpactEngine.ShortName(x.Symbol.Symbol)}  ({x.Symbol.File})");
            if (o.Explain)
            {
                var parts = Order.Where(k => x.Contributions.TryGetValue(k, out var v) && v != 0)
                    .Select(k => $"{Label[k]}{Extra(k, x)} {x.Contributions[k]:+0.0;-0.0}");
                c.Out.WriteLine("        " + (parts.Any() ? string.Join(" / ", parts) : "（寄与する信号なし）"));
                if (!x.InBudget) c.Out.WriteLine($"        入るには境界まで あと {res.CutScore - x.Score:0.0}（同点なら固定のハッシュ順）");
            }
        }
        if (o.Top == 0)
        {
            // 0.89A [仮案-78]: 予算の外だが、見落とさないように別に出すもの
            void Section(string title, List<ImpactCandidate> xs)
            {
                if (xs.Count == 0) return;
                c.Out.WriteLine($"{title}: {xs.Count} 件{(xs.Count > 10 ? "（上位 10）" : "")}");
                foreach (var x in xs.Take(10)) c.Out.WriteLine($"{x.Rank,4} 位 {x.Score,6:0.0}      {ImpactEngine.ShortName(x.Symbol.Symbol)}  ({x.Symbol.File})");
            }
            Section("起点に直接当たるのに予算に入らなかった関数（語を扱っている所。足し忘れを見る）", [.. res.StartsOutside]);
            Section("確かめる場所（境界より上のテストの関数。予算の外）", [.. res.Tests]);
        }
        c.Out.WriteLine($"表示 {shown.Count} 件" + (o.Explain ? "" : "（内訳は --explain、件数は --top N）"));
        return TraceApp.Ok;
    }

    /// <summary>洗い出しの実行を変更要求に記録し、候補を SQLite に保存する（振り分け <c>trace screen</c> の入力）。計算は Core の <see cref="ImpactRunner.Record"/>（画面と同じ）。</summary>
    static int Record(CmdCtx c, Options o, string ledgerDir, LedgerIndex index, AnalysisState st, AnalysisGraph graph, ImpactStart start, ImpactResult res, string rootName, IReadOnlyList<string> featureIds, List<StartSpec>? fixedStarts, out string? message)
    {
        message = null;
        try
        {
            var before = LedgerStore.Load(ledgerDir).ChangeRequests.TryGetValue(o.Cr!, out var crBefore) ? ImpactOps.DescribeStarts(crBefore.Starts) : "";
            var run = ImpactRunner.Record(c.Session(ledgerDir), index, o.Cr!, st, graph, start, res, rootName, featureIds, fixedStarts, new ImpactRunOptions(o.Comments, o.NoCochange, o.At, o.WithTests), c.Clock.GetLocalNow());
            message = $"  記録: {o.Cr} の洗い出し（実行 {run}、候補 {res.Budget} 件）。振り分けは `trace screen {o.Cr} --run {run}`";
            // 0.81A [仮案-67]: 起点を指定した実行は変更要求の起点も置き換える。置き換えたら黙らずに示す
            var after = LedgerStore.Load(ledgerDir).ChangeRequests.TryGetValue(o.Cr!, out var crAfter) ? ImpactOps.DescribeStarts(crAfter.Starts) : "";
            if (before.Length > 0 && before != after) message += $"\n  起点: 変更要求の起点を置き換えました（前: {before} → 今: {after}）。次の `trace impact --cr {o.Cr}` はこの起点で動きます";
            return TraceApp.Ok;
        }
        catch (ImpactRunException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            c.Err.WriteLine($"E_INTERNAL: 候補を保存できませんでした（{e.GetType().Name}）。もう一度 `trace impact --cr` を実行してください");
            return TraceApp.Internal;
        }
    }

    static string Extra(string k, ImpactCandidate x) => k switch
    {
        "graph" => $"（距離 {x.Dist}）", "data" => $"（共有の強さ {x.Data:0.0}）", "types" => $"（共有の強さ {x.Types:0.0}）", "cc" => $"（共変更 {x.Cc:0.00}）", _ => "",
    };

    static List<string> Split(IEnumerable<string> v) => [.. v.SelectMany(s => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))];
}
