namespace TraceLoop.Core.Ledger;

/// <summary>点検の指摘 1 件。<see cref="Subject"/> は指摘の対象の ID、<see cref="Related"/> は関係する ID。メッセージには ID・状態だけを入れる（題名・本文は入れない）。</summary>
public sealed record SweepFinding(string Code, Severity Severity, string Subject, string? Related, string Message, string? Suggest);

/// <summary>ソースの解析結果の、点検に要る部分（root ごと）。<see cref="Tree"/> は解析したときのソースの版、<see cref="Hashes"/> は記号 → 本体のハッシュ、<see cref="Containers"/> は型の記号。</summary>
public sealed record AnalysisView(string Tree, IReadOnlyDictionary<string, string> Hashes, IReadOnlySet<string> Containers,
    Index.AnalysisGraph? Graph = null, Func<string, bool, Impact.DiskState>? Disk = null);

/// <summary>
/// 台帳全体の点検（<c>trace sweep</c>。spec 04 §4.6）。<see cref="LedgerValidator"/>（書式・参照・決まりごとの検査）に対し、こちらは
/// 「記録どうしの食い違い・放置・やり忘れ」を拾って人に知らせる。**何も書かない**（YAML に書くのは人の決定だけ。R-04）。結果は計算して出す（保存しない）。
/// 解析結果（<see cref="AnalysisView"/>）を渡せば、機能の範囲の見失い・変化と、洗い出しが古いことも出す。
/// </summary>
public static class LedgerSweep
{
    public const int DefaultLongDays = 14;

    /// <summary>指摘の種類と見出し（出力の並び順）。</summary>
    public static readonly IReadOnlyList<(string Code, string Label)> Kinds =
    [
        ("S_PARENT_DONE", "親が結論済みなのに、派生した質問が未決"),
        ("S_CHILDREN_DONE", "派生した質問がすべて解決したのに、親が未決"),
        ("S_DEFER_EXPIRED", "保留の期限が過ぎた協議"),
        ("S_LONG_OPEN", "長く未決の協議"),
        ("S_REVIEW_STALE", "元の表の変更の確認が放置されている協議"),
        ("S_UNLINKED", "機能・親・変更要求のどれにも結び付かない未決"),
        ("S_ALT_OUTCOME", "決定と案の採否が食い違う協議"),
        ("S_CR_CLOSED_OPEN_Q", "終わった変更要求に、未決の協議が残っている"),
        ("S_WAIT_STATE", "開発アイテムの状態と、待っている協議の食い違い"),
        ("S_Q_NOT_IN_CR", "待っている協議が、変更要求の協議の一覧に無い"),
        ("S_NO_REFLECT", "決定したのに、反映する開発アイテムが無い"),
        ("S_DECISION_CHANGED", "決定が変わったのに、確かめ直していない開発アイテム"),
        ("S_RELATED_DECISION", "同じ機能の協議が決まった後も、確認されていない未決"),
        ("S_SCOPE_MISSING", "機能の範囲の記号が、今のソースに見つからない"),
        ("S_SCOPE_CHANGED", "機能の範囲の関数の本体が、確定したときから変わっている"),
        ("S_RUN_STALE", "洗い出しの後に、ソースが変わっている"),
        ("S_SCOPE_NO_HIT", "機能の範囲のファイル・フォルダの指定が、どの関数にも当たらない"),
        ("S_SCOPE_EXCLUDE_NO_HIT", "機能の「除く」指定が、何も除いていない"),
        ("S_SCOPE_OVERLAP", "2 つの機能の範囲に、同じ関数がある"),
        ("S_SCOPE_NOT_ANALYSED", "機能の範囲の全部が C# 以外（解析の対象外）"),
    ];

    static bool IsOpen(QStatus s) => s is QStatus.Unanswered or QStatus.Proposed;
    static bool IsResolved(QStatus s) => s is QStatus.Decided or QStatus.Answered or QStatus.Withdrawn;

    static int? Days(string? at, DateOnly today) =>
        at is { Length: >= 10 } && DateOnly.TryParse(at[..10], out var d) ? Math.Max(0, today.DayNumber - d.DayNumber) : null;

    public static List<SweepFinding> Run(LedgerSnapshot s, DateOnly today, int longDays = DefaultLongDays, IReadOnlyDictionary<string, AnalysisView>? analysis = null)
    {
        var res = new List<SweepFinding>();
        if (!s.Loadable) return res;
        void Add(string code, Severity sev, string subject, string? related, string msg, string? suggest = null) => res.Add(new SweepFinding(code, sev, subject, related, msg, suggest));

        var qs = s.Discussions;
        var children = qs.Values.Where(q => q.Parent is not null).ToLookup(q => q.Parent!);
        var crsOfQ = s.ChangeRequests.Values.SelectMany(c => c.Questions.Select(q => (q, c))).ToLookup(x => x.q, x => x.c);

        foreach (var q in qs.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            // ---- 親子 ----
            if (q.Parent is { } p && qs.TryGetValue(p, out var parent) && IsOpen(q.Status) && IsResolved(parent.Status))
                Add("S_PARENT_DONE", parent.Status == QStatus.Withdrawn ? Severity.Warning : Severity.Info, q.Id, p,
                    $"親 {p} は「{Jp.Name(parent.Status)}」ですが、派生した質問 {q.Id} が未決です", "親の結論で解決していないか確かめる（解決していれば trace qa proceed / answer / withdraw）");
            var kids = children[q.Id].ToList();
            if (IsOpen(q.Status) && kids.Count > 0 && kids.All(k => IsResolved(k.Status)))
                Add("S_CHILDREN_DONE", Severity.Info, q.Id, string.Join("・", kids.Select(k => k.Id)), $"派生した質問 {kids.Count} 件がすべて解決しましたが、親 {q.Id} が未決です", "親の回答・決定を記録する");

            // ---- 保留の期限・長く未決・元の表の確認の放置 ----
            if (q.Status == QStatus.Deferred && q.Deferred?.Until is { } until && DateOnly.TryParse(until, out var ud) && ud < today)
                Add("S_DEFER_EXPIRED", Severity.Warning, q.Id, null, $"{q.Id} の保留の期限（{until}）が過ぎています", "再協議に戻す（trace qa reopen）か、期限を改めて保留する");
            if (IsOpen(q.Status) && longDays > 0 && Days(q.Asked?.At, today) is { } days && days >= longDays)
                Add("S_LONG_OPEN", Severity.Info, q.Id, null, $"{q.Id} は {days} 日、未決です（{Jp.Name(q.Status)}）");
            if (q.NeedsReview is { } nr && longDays > 0 && Days(nr.At, today) is { } rd && rd >= longDays)
                Add("S_REVIEW_STALE", Severity.Info, q.Id, null, $"{q.Id} の「元の表の内容が変わりました」が {rd} 日、確認されていません", "内容を確かめて、採用案を決め直すか、そのままにする");

            // ---- 結び付き ----
            if (IsOpen(q.Status) && q.Refs.Count == 0 && q.Parent is null && !crsOfQ[q.Id].Any())
                Add("S_UNLINKED", Severity.Info, q.Id, null, $"未決の {q.Id} は、機能・親の質問・変更要求のどれにも結び付いていません", "機能や変更要求に結び付ける（trace qa link）");

            // ---- 決定と案の採否 ----
            var adopted = q.Alternatives.Where(a => a.Outcome == Outcome.Adopted).Select(a => a.Id).ToList();
            if (q.Status == QStatus.Decided)
            {
                if (adopted.Count != 1 || adopted[0] != q.Decision?.Alternative)
                    Add("S_ALT_OUTCOME", Severity.Warning, q.Id, q.Decision?.Alternative, $"{q.Id} は決定済みですが、案の「採用」が {adopted.Count} 件です（決定: {q.Decision?.Alternative ?? "なし"}）", "採用案を決め直す（trace qa decide）");
            }
            else if (adopted.Count > 0)
                Add("S_ALT_OUTCOME", Severity.Warning, q.Id, string.Join("・", adopted), $"{q.Id} は「{Jp.Name(q.Status)}」なのに、案 {string.Join("・", adopted)} が「採用」になっています");

            // ---- 決定したのに反映するアイテムが無い ----
            if (q.Status == QStatus.Decided && q.Decision is { } dc)
            {
                var live = crsOfQ[q.Id].Where(c => c.Status is not (CrStatus.Done or CrStatus.Cancelled)).ToList();
                if (live.Count > 0 && !s.ChangeRequests.Values.SelectMany(c => c.Items).Any(i => i.DecidedBy == dc.Alternative))
                    Add("S_NO_REFLECT", Severity.Info, q.Id, string.Join("・", live.Select(c => c.Id)), $"{q.Id} は {dc.Alternative} に決定済みで、変更要求 {string.Join("・", live.Select(c => c.Id))} に結び付いていますが、採用案を反映する開発アイテム（decided_by）がありません", "開発アイテムを足す（trace item add）");
            }
        }

        // ---- 後から決まった、同じ機能の協議（確認の促し。断定しない。人が確かめた結果は related[] に残る） ----
        foreach (var p in LedgerRipple.ForOpen(s))
            Add("S_RELATED_DECISION", Severity.Info, p.Subject, p.Source, $"未決の {p.Subject} は、同じ機能 {p.Feature} の協議 {p.Source}（{p.SourceStatus}、{p.SourceOn}）が決まった後も、確認されていません",
                "関係を確かめる（付随して解決・関連として記録・関係なし。未決一覧の「関連する決定」）");

        // ---- 変更要求・開発アイテム ----
        foreach (var c in s.ChangeRequests.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
        {
            if (c.Status is CrStatus.Done or CrStatus.Cancelled)
                // 持ち越し（trace cr close --carry-over）で、まだ終わっていない別の変更要求に結び付いている協議は、残っているのではなく引き継がれている
                foreach (var qid in c.Questions.Where(x => qs.TryGetValue(x, out var q) && IsOpen(q.Status) && !crsOfQ[x].Any(o => o.Id != c.Id && o.Status is not (CrStatus.Done or CrStatus.Cancelled))))
                    Add("S_CR_CLOSED_OPEN_Q", Severity.Warning, c.Id, qid, $"{c.Id} は「{Jp.Name(c.Status)}」ですが、結び付いた協議 {qid} が未決です", "協議を解決するか、結び付きを見直す");
            foreach (var it in c.Items)
            {
                if (it.Status == ItemStatus.Waiting && it.WaitingFor.Count == 0)
                    Add("S_WAIT_STATE", Severity.Warning, it.Id, null, $"{it.Id} は「協議待ち」ですが、待っている協議（waiting_for）がありません", "状態を戻す（trace item status）か、協議を結ぶ（trace qa wait）");
                else if (it.WaitingFor.Count > 0 && it.Status is ItemStatus.Implemented or ItemStatus.Tested or ItemStatus.Verified)
                    Add("S_WAIT_STATE", Severity.Info, it.Id, string.Join("・", it.WaitingFor), $"{it.Id} は「{Jp.Name(it.Status)}」ですが、待っている協議 {string.Join("・", it.WaitingFor)} が残っています", "待ちを解除する（trace qa release）");
                if (it.DecidedBy is { } db && it.Status != ItemStatus.OutOfScope && it.History.LastOrDefault(h => h.Field == "decided_by") is { Reason: { } rr } && rr.StartsWith(QaOps.DecisionChangedReason, StringComparison.Ordinal))
                    Add("S_DECISION_CHANGED", it.Status is ItemStatus.Implemented or ItemStatus.Tested or ItemStatus.Verified ? Severity.Warning : Severity.Info, it.Id, Ids.ParentOfAlt(db),
                        $"{it.Id}（{Jp.Name(it.Status)}）の根拠の決定が {Ids.ParentOfAlt(db)} で変わり、{db} に付け替わりましたが、確かめ直していません", "決定に合わせて見直し、確かめたら trace item reconfirm");
                foreach (var w in it.WaitingFor.Where(w => qs.ContainsKey(w) && !c.Questions.Contains(w)))
                    Add("S_Q_NOT_IN_CR", Severity.Info, it.Id, w, $"{it.Id} が待つ {w} が、{c.Id} の協議の一覧（questions）にありません", "結び付ける（trace qa link）");
            }
        }

        // ---- ソースとの照合（解析結果があるとき） ----
        if (analysis is not null)
        {
            foreach (var f in s.Features.Values.Where(f => f.Status == RecordStatus.Active && f.Scope is not null).OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                var anchors = f.Scope!.Entries.Select(e => e.Anchor).Concat(f.Scope.Include).Where(a => a.Symbol is not null).DistinctBy(a => (a.Root, a.Symbol));
                int missing = 0, changed = 0;
                foreach (var a in anchors)
                {
                    if (!analysis.TryGetValue(a.Root, out var v)) continue;
                    var exists = v.Hashes.ContainsKey(a.Symbol!) || v.Containers.Contains(a.Symbol!);
                    if (!exists) missing++;
                    else if (a.Hash is { } h && v.Hashes.TryGetValue(a.Symbol!, out var now) && now != h) changed++;
                }
                if (missing > 0) Add("S_SCOPE_MISSING", Severity.Warning, f.Id, null, $"{f.Id} の範囲の記号 {missing} 件が、今のソースに見つかりません（改名・移動・削除）", "範囲を見直す（付け替え）");
                if (changed > 0) Add("S_SCOPE_CHANGED", Severity.Info, f.Id, null, $"{f.Id} の範囲の関数 {changed} 件の本体が、確定したときから変わっています", "内容を確かめて、範囲を確認し直す");

                // ---- ファイル・フォルダの指定と「除く」、重なり（解析のグラフがあるとき。[仮案-59]）----
                var rootName = f.Scope.Entries.Select(e => e.Anchor.Root).Concat(f.Scope.Include.Select(a => a.Root)).Concat(f.Scope.Exclude.Select(a => a.Root)).FirstOrDefault();
                if (rootName is null || !analysis.TryGetValue(rootName, out var view) || view.Graph is not { } graph) continue;
                var rep = Impact.ScopeInspect.Inspect(f, graph, view.Disk);
                var miss = rep.Include.Where(h => Impact.ScopeInspect.IsPathAnchor(h.Anchor) && h.Reason is Impact.ScopeReason.Missing or Impact.ScopeReason.NoHit).ToList();
                if (miss.Count > 0)
                    Add("S_SCOPE_NO_HIT", Severity.Warning, f.Id, null, $"{f.Id} の範囲のファイル・フォルダ {miss.Count} 件が、どの関数にも当たりません（見つからない {miss.Count(h => h.Reason == Impact.ScopeReason.Missing)}・当たらない {miss.Count(h => h.Reason == Impact.ScopeReason.NoHit)}）", "範囲を直す（trace features scope）");
                var idle = rep.Exclude.Count(h => h.Funcs == 0);
                if (idle > 0) Add("S_SCOPE_EXCLUDE_NO_HIT", Severity.Info, f.Id, null, $"{f.Id} の「除く」指定 {idle} 件が、何も除いていません（古い指定かもしれません）", "不要なら外す（trace features scope --remove）");
                if (rep.AllNotAnalysed) Add("S_SCOPE_NOT_ANALYSED", Severity.Info, f.Id, null, $"{f.Id} の範囲は C# 以外のファイルだけです（解析の対象外。抜けではありません）");
            }
            foreach (var grp in s.Features.Values.Where(f => f.Status == RecordStatus.Active && f.Scope is not null)
                .GroupBy(f => f.Scope!.Entries.Select(e => e.Anchor.Root).Concat(f.Scope.Include.Select(a => a.Root)).FirstOrDefault() ?? "").OrderBy(g => g.Key, StringComparer.Ordinal))
                if (analysis.TryGetValue(grp.Key, out var gv) && gv.Graph is { } gg)
                    foreach (var (a, b, n) in Impact.ScopeInspect.Overlaps(grp.OrderBy(f => f.Id, StringComparer.Ordinal), gg))
                        Add("S_SCOPE_OVERLAP", Severity.Info, a, b, $"{a} と {b} の範囲に、同じ関数が {n} 件あります（重なりは誤りとは限りません）", "意図した重なりか確かめる");
            foreach (var c in s.ChangeRequests.Values.Where(c => c.Status is not (CrStatus.Done or CrStatus.Cancelled) && c.AnalysisRuns.Count > 0).OrderBy(x => x.Id, StringComparer.Ordinal))
            {
                var last = c.AnalysisRuns[^1];
                if (analysis.TryGetValue(last.Source.Root, out var v) && v.Tree != last.Source.Tree)
                    Add("S_RUN_STALE", Severity.Info, c.Id, null, $"{c.Id} の洗い出し（run {last.Run}）の後に、root {last.Source.Root} のソースが変わっています", "洗い出しをやり直す（trace impact）");
            }
        }
        return res;
    }

    /// <summary>種類ごとの件数。</summary>
    public static Dictionary<string, long> Counts(IEnumerable<SweepFinding> f) => f.GroupBy(x => x.Code).ToDictionary(g => g.Key, g => (long)g.Count());
}
