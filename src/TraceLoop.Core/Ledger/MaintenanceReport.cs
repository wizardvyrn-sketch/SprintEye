using System.Net;
using System.Text;

namespace TraceLoop.Core.Ledger;

/// <summary>出力資料の部品（見出し・段落・表・箇条書き）。HTML と Markdown の両方に書き出す。</summary>
public abstract record ReportBlock;
public sealed record RHeading(int Level, string Text) : ReportBlock;
public sealed record RPara(string Text) : ReportBlock;
public sealed record RList(IReadOnlyList<string> Items) : ReportBlock;
public sealed record RTable(IReadOnlyList<string> Headers, IReadOnlyList<IReadOnlyList<string>> Rows) : ReportBlock;

public sealed record ReportDoc(string Title, IReadOnlyList<ReportBlock> Blocks)
{
    static string One(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s*[\r\n]+\s*", " ");

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        foreach (var b in Blocks)
            switch (b)
            {
                case RHeading h: sb.Append('\n').Append(new string('#', h.Level)).Append(' ').Append(One(h.Text)).Append("\n\n"); break;
                case RPara p: sb.Append(p.Text.Trim()).Append("\n\n"); break;
                case RList l: foreach (var i in l.Items) sb.Append("- ").Append(One(i)).Append('\n'); sb.Append('\n'); break;
                case RTable t:
                    sb.Append("| ").Append(string.Join(" | ", t.Headers)).Append(" |\n|").Append(string.Concat(t.Headers.Select(_ => "---|"))).Append('\n');
                    foreach (var r in t.Rows) sb.Append("| ").Append(string.Join(" | ", r.Select(c => One(c).Replace("|", "\\|")))).Append(" |\n");
                    sb.Append('\n'); break;
            }
        return sb.ToString().TrimStart('\n');
    }

    public string ToHtml()
    {
        static string E(string s) => WebUtility.HtmlEncode(s);
        var sb = new StringBuilder();
        sb.Append("<!doctype html>\n<html lang=\"ja\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
          .Append("<title>").Append(E(Title)).Append("</title><style>")
          .Append("body{font:14px/1.6 'Yu Gothic UI','Meiryo',sans-serif;margin:24px auto;max-width:1100px;padding:0 16px;color:#1d2330}")
          .Append("h1{font-size:22px}h2{font-size:18px;margin-top:32px;border-bottom:2px solid #d0d6e2;padding-bottom:4px}h3{font-size:15px;margin-top:24px}")
          .Append("table{border-collapse:collapse;width:100%;margin:8px 0 16px;font-size:13px}th,td{border:1px solid #c9d0de;padding:4px 8px;vertical-align:top;text-align:left}th{background:#eef1f7}")
          .Append("code{background:#eef1f7;padding:0 4px;border-radius:3px}@media print{body{max-width:none}}")
          .Append("@media (prefers-color-scheme:dark){body{background:#12151c;color:#dfe3ee}th{background:#1d2230}th,td{border-color:#394156}h2{border-color:#394156}code{background:#1d2230}}")
          .Append("</style></head><body>\n");
        foreach (var b in Blocks)
            switch (b)
            {
                case RHeading h: sb.Append($"<h{h.Level}>").Append(E(h.Text)).Append($"</h{h.Level}>\n"); break;
                case RPara p: sb.Append("<p>").Append(E(p.Text.Trim()).Replace("\n", "<br>")).Append("</p>\n"); break;
                case RList l: sb.Append("<ul>"); foreach (var i in l.Items) sb.Append("<li>").Append(E(i)).Append("</li>"); sb.Append("</ul>\n"); break;
                case RTable t:
                    sb.Append("<table><thead><tr>").Append(string.Concat(t.Headers.Select(x => $"<th>{E(x)}</th>"))).Append("</tr></thead><tbody>");
                    foreach (var r in t.Rows) sb.Append("<tr>").Append(string.Concat(r.Select(c => $"<td>{E(c).Replace("\n", "<br>")}</td>"))).Append("</tr>");
                    sb.Append("</tbody></table>\n"); break;
            }
        return sb.Append("</body></html>\n").ToString();
    }
}

/// <summary>
/// 保守資料（<c>trace report</c>、spec 04 §4.8）: その時点の台帳の写し。機能一覧・変更要求と経緯・決定事項・未了（バックログ）・機能と変更要求の対応。
/// プロジェクトの終了や区切りのときに出し、保守・引き継ぎ・次の開発の材料にする。<b>取り込んだままで人が確認していない記録は「下書き」と印を付ける</b>（確かなものと区別するため）。
/// 台帳を読むだけ。ソースの場所（この PC 固有のパス）は書かない。
/// </summary>
public static class MaintenanceReport
{
    static bool IsDraft(IReadOnlyList<HistoryEntry> h) => h.Count > 0 && h.All(x => x.Cause == HistoryCause.Import);
    static string Mark(bool draft) => draft ? "下書き" : "";
    static string Cut(string? s, int n = 80) => s is null ? "" : s.Length <= n ? s : s[..n] + "…";
    static string AnchorText(Anchor? a) => a is null ? "" : a.File + (a.Locator is null ? "" : $"（{a.Locator}）");

    /// <summary>ソースの版（Git の HEAD。<c>.git</c> を読むだけ）。読めなければ null。</summary>
    public static string? ReadGitRev(string repoPath)
    {
        try
        {
            var git = Path.Combine(repoPath, ".git");
            var headFile = Path.Combine(git, "HEAD");
            if (!File.Exists(headFile)) return null;
            var head = File.ReadAllText(headFile).Trim();
            if (!head.StartsWith("ref:", StringComparison.Ordinal)) return head.Length >= 12 ? head[..12] : head;
            var rf = head[4..].Trim();
            var refPath = Path.Combine(git, rf.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(refPath)) { var v = File.ReadAllText(refPath).Trim(); return v.Length >= 12 ? v[..12] : v; }
            var packed = Path.Combine(git, "packed-refs");
            if (File.Exists(packed))
                foreach (var line in File.ReadLines(packed))
                    if (line.EndsWith(" " + rf, StringComparison.Ordinal)) return line[..Math.Min(12, line.IndexOf(' '))];
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static ReportDoc Build(LedgerSnapshot snap, DateTimeOffset now, string toolVersion, IReadOnlyDictionary<string, string?>? sourceRevs = null)
    {
        var system = snap.Config?.System ?? "(system)";
        var b = new List<ReportBlock>();
        var crs = snap.ChangeRequests.Values.OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
        var features = snap.Features.Values.OrderBy(f => f.Id, StringComparer.Ordinal).ToList();
        var qs = snap.Discussions.Values.OrderBy(q => q.Id, StringComparer.Ordinal).ToList();
        var allItems = crs.SelectMany(c => c.Items).ToList();
        var drafts = features.Count(f => IsDraft(f.History)) + allItems.Count(i => IsDraft(i.History)) + qs.Count(q => IsDraft(q.History));

        b.Add(new RHeading(1, $"{system} 保守資料（台帳の写し）"));
        b.Add(new RPara($"出力: {now:yyyy-MM-dd HH:mm}／TraceLoop {toolVersion}／台帳の system: {system}"));
        var rootLines = (snap.Config?.Roots ?? []).Select(r =>
        {
            var rev = sourceRevs is not null && sourceRevs.TryGetValue(r.Name, out var v) ? v : null;
            return $"root {r.Name}（構成管理: {Jp.Name(r.Scm)}{(rev is null ? "" : $"、出力時点の版: {rev}")}）";
        }).ToList();
        if (rootLines.Count > 0) b.Add(new RList(rootLines));
        b.Add(new RPara("この資料は台帳（人が確認した記録と、取り込みで入った下書き）から作った**写し**です。「下書き」印のものは、取り込んだままで人が内容を直していない・確認していない記録です。確かなものとして使う前に確かめてください。"
            .Replace("**", "")));

        // ---- 1. サマリー ----
        b.Add(new RHeading(2, "1. サマリー"));
        string Count<T>(IEnumerable<T> xs, Func<T, string> key) => string.Join("・", xs.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} {g.Count()}"));
        b.Add(new RTable(["項目", "件数", "内訳"],
        [
            ["機能", features.Count.ToString(), Count(features, f => Jp.Name(f.Status))],
            ["変更要求", crs.Count.ToString(), Count(crs, c => Jp.Name(c.Status))],
            ["開発アイテム", allItems.Count.ToString(), Count(allItems, i => Jp.Name(i.Status))],
            ["協議事項", qs.Count.ToString(), Count(qs, q => Jp.Name(q.Status))],
            ["下書き（取り込みのまま）", drafts.ToString(), "機能・アイテム・協議の合計"],
        ]));

        // ---- 2. 機能一覧 ----
        b.Add(new RHeading(2, "2. 機能一覧"));
        string[] CrsOf(Feature f) => crs.Where(c => c.Starts.Any(s => s.Feature == f.Id) || c.Items.Any(i => i.Function == f.Id)).Select(c => c.Id).ToArray();
        b.Add(new RTable(["ID", "名前", "要約", "主なファイル", "既存の文書", "関係する変更要求", "状態・印"],
            [.. features.Select(f =>
            {
                var files = (f.Scope?.Include ?? []).Select(a => a.File).Concat((f.Scope?.Entries ?? []).Select(e => e.Anchor.File)).Distinct().ToList();
                var shown = string.Join("、", files.Take(5)) + (files.Count > 5 ? $"、ほか {files.Count - 5}" : "");
                var docs = string.Join("、", (f.Doc?.Refs ?? []).Select(d => d.File + (d.Section is null ? "" : $" {d.Section}")));
                return (IReadOnlyList<string>)[f.Id, f.Name, f.Summary ?? "", shown, docs, string.Join("、", CrsOf(f)), string.Join("・", new[] { Jp.Name(f.Status), Mark(IsDraft(f.History)) }.Where(x => x != ""))];
            })]));

        // ---- 3. 変更要求と経緯 ----
        b.Add(new RHeading(2, "3. 変更要求と経緯"));
        foreach (var c in crs)
        {
            b.Add(new RHeading(3, $"{c.Id} {c.Title}（{Jp.Name(c.Status)}）"));
            var meta = new List<string>();
            if (c.Background is not null) meta.Add($"背景: {c.Background}");
            if (c.ExternalRefs.Count > 0) meta.Add($"外部の管理番号: {string.Join("、", c.ExternalRefs)}");
            if (c.Starts.Count > 0) meta.Add($"関係する機能: {string.Join("、", c.Starts.Where(s => s.Feature is not null).Select(s => $"{s.Feature} {snap.Features.GetValueOrDefault(s.Feature!)?.Name}"))}");
            if (c.Questions.Count > 0) meta.Add($"関係する協議: {string.Join("、", c.Questions.Select(q => $"{q}（{(snap.Discussions.TryGetValue(q, out var d) ? Jp.Name(d.Status) : "不明")}）"))}");
            if (c.Closed is { } cl) meta.Add($"閉じた記録: {cl.At[..10]} {cl.By}{(cl.Forced == true ? "（強制）" : "")}{(cl.Reason is null ? "" : $" — {cl.Reason}")}");
            if (IsDraft(c.History)) meta.Add("印: 下書き（取り込みのまま）");
            if (meta.Count > 0) b.Add(new RList(meta));
            if (c.Items.Count > 0)
                b.Add(new RTable(["ID", "種類", "状態", "要約", "機能", "影響個所", "根拠の決定"],
                    [.. c.Items.Select(i => (IReadOnlyList<string>)[i.Id, Jp.Name(i.Kind), Jp.Name(i.Status) + (IsDraft(i.History) ? "（下書き）" : ""), i.Summary + (i.Reason is null ? "" : $"（理由: {i.Reason}）"),
                        i.Function is null ? "" : $"{i.Function} {snap.Features.GetValueOrDefault(i.Function)?.Name}", AnchorText(i.Anchor), i.DecidedBy ?? ""])]));
        }

        // ---- 4. 決定事項 ----
        b.Add(new RHeading(2, "4. 決定事項と回答"));
        var decided = qs.Where(q => q.Status is QStatus.Decided or QStatus.Answered).ToList();
        if (decided.Count == 0) b.Add(new RPara("決定・回答済みの協議事項はありません。"));
        else
            b.Add(new RTable(["ID", "見出し・質問", "結論", "理由（採用案のメリット・デメリット）／回答", "決めた人・日", "反映するアイテム", "不採用の案"],
                [.. decided.Select(q =>
                {
                    var alt = q.Decision is { } dc ? q.Alternatives.FirstOrDefault(a => a.Id == dc.Alternative) : null;
                    var concl = alt is null ? Jp.Name(q.Status) : $"{alt.Id} {alt.Summary}";
                    var why = alt is null ? q.Answer ?? "" : string.Join("／", new[] { alt.Pros is null ? null : $"メリット: {alt.Pros}", alt.Cons is null ? null : $"デメリット: {alt.Cons}", q.Decision?.Note }.Where(x => x is not null));
                    var by = q.Decision is { } d2 ? $"{d2.At[..10]} {d2.By}" : q.Answered is { } an ? $"{an.At} {an.By}" : "";
                    var items = alt is null ? "" : string.Join("、", QaOps.DependentsOf(snap, alt.Id));
                    var rej = string.Join("／", q.Alternatives.Where(a => a.Outcome == Outcome.Rejected).Select(a => $"{a.Id} {Cut(a.Summary, 40)}{(a.RejectedReason is null ? "" : $"（{a.RejectedReason}）")}"));
                    return (IReadOnlyList<string>)[q.Id, q.Title + (q.Question is null ? "" : $"\n{q.Question}"), concl, why, by, items, rej];
                })]));

        // ---- 5. 未了（バックログ） ----
        b.Add(new RHeading(2, "5. 未了・バックログ"));
        var backlog = BacklogView.Compute(snap);
        if (backlog.Count == 0) b.Add(new RPara("未了のアイテム・未決の協議はありません。"));
        foreach (var g in backlog)
        {
            b.Add(new RHeading(3, g.Id.Length == 0 ? g.Title : $"{g.Id} {g.Title}（{Jp.Name(g.Status!.Value)}）"));
            if (g.Items.Count > 0) b.Add(new RTable(["アイテム", "種類", "状態", "要約"], [.. g.Items.Select(i => (IReadOnlyList<string>)[i.Id, Jp.Name(i.Kind), Jp.Name(i.Status), i.Summary])]));
            if (g.Questions.Count > 0) b.Add(new RTable(["協議", "状態", "見出し"], [.. g.Questions.Select(q => (IReadOnlyList<string>)[q.Id, Jp.Name(q.Status), q.Title])]));
        }

        // ---- 6. 対応表 ----
        b.Add(new RHeading(2, "6. 機能と変更要求の対応"));
        b.Add(new RTable(["機能", "変更要求（アイテム数）", "未決の協議"],
            [.. features.Select(f =>
            {
                var cr = crs.Select(c => (c.Id, n: c.Items.Count(i => i.Function == f.Id), start: c.Starts.Any(s => s.Feature == f.Id))).Where(x => x.n > 0 || x.start).Select(x => $"{x.Id}（{x.n}）");
                var open = qs.Where(q => q.Status is QStatus.Unanswered or QStatus.Proposed or QStatus.Deferred && q.Refs.Any(r => r.To == f.Id)).Select(q => q.Id);
                return (IReadOnlyList<string>)[$"{f.Id} {f.Name}", string.Join("、", cr), string.Join("、", open)];
            })]));
        return new ReportDoc($"{system} 保守資料", b);
    }
}
