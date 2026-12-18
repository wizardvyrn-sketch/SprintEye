using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Import;

public sealed record QaImportResult(IReadOnlyList<Discussion> Created, IReadOnlyList<Discussion> Updated, int Skipped, IReadOnlyList<string> Warnings, long LastSerial, int Alternatives);

/// <summary>
/// Excel / CSV の Q&amp;A 表を、協議事項 Q（と案）にする（spec 04 §4.4・03 §3.6.7）。元の表の書き方の違い（案の書き方 3 通り・列の名前・状態の表記）は
/// 取り込み設定（<see cref="QaProfile"/>）で吸収し、台帳では常に同じ形に揃える（D-13）。再取り込みは元の位置（ファイル名・シート・No）で同じ Q を見つけ、
/// 内容が変わっていれば更新して <c>needs_review</c> を付ける（変わっていなければ何もしない）。警告は件数と位置（シート・No）だけで、本文は含めない。
/// </summary>
public static partial class QaImporter
{
    sealed class RawAlt
    {
        public string Letter = "";
        public string Summary = "";
        public string? Pros, Cons, By, At, OutcomeText;
    }

    sealed class RawQ
    {
        public string Sheet = "", No = "";
        public int Row;
        public string? AskedAt, AskedBy, Question, AnsweredBy, AnsweredAt, Answer, StatusText, Refs;
        public string? ParentNo;
        public List<RawAlt> Alts = [];
        public string Hash = "";
    }

    [GeneratedRegex(@"^(\d+)-([A-Z]{1,2})$")] private static partial Regex BranchAlt();
    [GeneratedRegex(@"^(\d+)-(\d+)$")] private static partial Regex Derived();
    [GeneratedRegex(@"[FT]\d{4}_\d{3}")] private static partial Regex IdRx();
    [GeneratedRegex(@"^\s*案\s*([A-Z]{1,2})(?![A-Za-z])")] private static partial Regex AdoptedRx();
    [GeneratedRegex(@"案\s*([A-Z]{1,2})\s*(?:に決定|で決定|を採用|で進め|[（(])")] private static partial Regex AdoptedAnyRx();

    static readonly Dictionary<string, QStatus> BuiltinStatus = new()
    {
        ["回答済"] = QStatus.Answered, ["回答済み"] = QStatus.Answered, ["回答済み(決定不要)"] = QStatus.Answered,
        ["決定済"] = QStatus.Decided, ["決定済み"] = QStatus.Decided, ["取下げ"] = QStatus.Withdrawn, ["取り下げ済み"] = QStatus.Withdrawn,
    };

    // ---- 小さな部品 ----
    static string? Col(string?[] row, Dictionary<string, int> idx, string key) => idx.TryGetValue(key, out var c) && c < row.Length ? row[c] : null;

    public static string? NormalizeDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().Replace('/', '-');
        return DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
    }

    static (Outcome? Outcome, string? Reason) ParseOutcome(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var t = text.Trim();
        string? Paren() { var m = Regex.Match(t, @"[（(](.+)[）)]"); return m.Success ? m.Groups[1].Value.Trim() : null; }
        if (t.StartsWith("不採用")) return (Outcome.Rejected, Paren());
        if (t.StartsWith("採用")) return (Outcome.Adopted, null);
        if (t.StartsWith("未決")) return (Outcome.Open, null);
        return (null, null);
    }

    static string Title(string? question, string no)
    {
        var first = (question ?? "").Split('\n')[0].Trim();
        if (first.Length == 0) return $"（質問 {no}）";
        return first.Length > 40 ? first[..40] + "…" : first;
    }

    static string Hash12(IEnumerable<string?> parts) => "v1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u0001", parts.Select(p => p ?? ""))))).ToLowerInvariant()[..12];

    // ---- 表 → 生の行 ----
    static List<RawQ> ReadRaw(QaProfile profile, IReadOnlyList<QaTable> tables, bool single, List<string> warnings)
    {
        var raws = new List<RawQ>();
        foreach (var (def, i) in profile.Sheets.Select((d, i) => (d, i)))
        {
            var table = single ? (i == 0 ? tables[0] : null) : tables.FirstOrDefault(t => t.Name == def.Name);
            if (table is null) { if (!single) warnings.Add($"シート「{def.Name}」がありません（設定にあるが、ファイルに無い）"); continue; }
            var header = table.Rows.Count >= def.HeaderRow ? table.Rows[def.HeaderRow - 1] : [];
            var byName = new Dictionary<string, int>();
            for (var c = 0; c < header.Length; c++) if (header[c] is { } h) byName.TryAdd(h, c);
            var idx = new Dictionary<string, int>();
            foreach (var (key, head) in def.Columns)
            {
                if (!byName.TryGetValue(head, out var c)) throw new QaImportException($"シート「{def.Name}」の{def.HeaderRow}行目に見出し「{head}」（{key}）がありません");
                idx[key] = c;
            }
            var altIdx = new Dictionary<string, int>();
            foreach (var (letter, head) in def.AltColumns)
            {
                if (!Regex.IsMatch(letter, "^[A-Z]{1,2}$")) throw new QaImportException($"案の記号は英大文字 1〜2 字にしてください: {letter}");
                if (!byName.TryGetValue(head, out var c)) throw new QaImportException($"シート「{def.Name}」の{def.HeaderRow}行目に案の見出し「{head}」がありません");
                altIdx[letter] = c;
            }

            RawQ? lastQ = null;
            var byNo = new Dictionary<string, RawQ>();
            for (var r = def.HeaderRow + 1; r <= table.Rows.Count; r++)
            {
                var row = table.Rows[r - 1];
                var no = Col(row, idx, "no");
                var question = Col(row, idx, "question");
                if (no is null && question is null) continue;
                if (no is null) { warnings.Add($"{def.Name} 行 {r}: No が空なので読み飛ばしました"); continue; }

                var ba = def.AltStyle == "branch-rows" ? BranchAlt().Match(no) : Match.Empty;
                if (ba.Success)
                {
                    if (!byNo.TryGetValue(ba.Groups[1].Value, out var owner)) { warnings.Add($"{def.Name} No {no}: 案の親の質問 {ba.Groups[1].Value} が見つかりません"); continue; }
                    var alt = new RawAlt { Letter = ba.Groups[2].Value, Summary = Regex.Replace(question ?? "", @"^[（(]案[）)]\s*", ""), By = Col(row, idx, "asked_by"), At = owner.AskedAt };
                    foreach (var part in (Col(row, idx, "answer") ?? "").Split(['／', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var kv = Regex.Match(part, @"^(メリット|デメリット|結論|結果)[:：]\s*(.*)$", RegexOptions.Singleline);
                        if (!kv.Success) continue;
                        switch (kv.Groups[1].Value) { case "メリット": alt.Pros = kv.Groups[2].Value; break; case "デメリット": alt.Cons = kv.Groups[2].Value; break; default: alt.OutcomeText = kv.Groups[2].Value; break; }
                    }
                    if (alt.Summary.Length > 0) owner.Alts.Add(alt);
                    continue;
                }
                var q = new RawQ
                {
                    Sheet = def.Name, No = no, Row = r, Question = question, AskedBy = Col(row, idx, "asked_by"), AskedAt = NormalizeDate(Col(row, idx, "asked_at")),
                    AnsweredBy = Col(row, idx, "answered_by"), AnsweredAt = NormalizeDate(Col(row, idx, "answered_at")), Answer = Col(row, idx, "answer"),
                    StatusText = Col(row, idx, "status"), Refs = Col(row, idx, "refs"),
                };
                var dm = Derived().Match(no);
                if (dm.Success) q.ParentNo = dm.Groups[1].Value;
                foreach (var (letter, c) in altIdx)
                    if (c < row.Length && row[c] is { } text) q.Alts.Add(new RawAlt { Letter = letter, Summary = text, By = q.AskedBy, At = q.AskedAt });
                if (!byNo.TryAdd(no, q)) { warnings.Add($"{def.Name} No {no}: No が重複しています（先の行だけ取り込みました）"); continue; }
                raws.Add(q); lastQ = q;
            }
            _ = lastQ;
        }

        // 別シートの案: 「対象シート」+ No で質問に結び付け、同じ記号の案があれば詳細を補い、なければ足す
        if (profile.AltSheet is { } asd)
        {
            var at = tables.FirstOrDefault(t => t.Name == asd.Name);
            if (at is null) warnings.Add($"案のシート「{asd.Name}」がありません");
            else
            {
                var header = at.Rows.Count > 0 ? at.Rows[0] : [];
                var idx = new Dictionary<string, int>();
                foreach (var (key, head) in asd.Columns)
                {
                    var c = Array.IndexOf(header, head);
                    if (c < 0) throw new QaImportException($"案のシート「{asd.Name}」の1行目に見出し「{head}」（{key}）がありません");
                    idx[key] = c;
                }
                for (var r = 2; r <= at.Rows.Count; r++)
                {
                    var row = at.Rows[r - 1];
                    var sheet = Col(row, idx, "sheet"); var no = Col(row, idx, "no"); var letter = Col(row, idx, "id");
                    if (sheet is null || no is null || letter is null) continue;
                    var q = raws.FirstOrDefault(x => x.Sheet == sheet && x.No == no);
                    if (q is null) { warnings.Add($"{asd.Name} 行 {r}: 対象の質問（{sheet} No {no}）がありません"); continue; }
                    if (!Regex.IsMatch(letter, "^[A-Z]{1,2}$")) { warnings.Add($"{asd.Name} 行 {r}: 案の記号が英大文字 1〜2 字ではありません"); continue; }
                    var alt = q.Alts.FirstOrDefault(a => a.Letter == letter);
                    if (alt is null) { alt = new RawAlt { Letter = letter, Summary = Col(row, idx, "summary") ?? "" }; q.Alts.Add(alt); }
                    alt.Pros ??= Col(row, idx, "pros"); alt.Cons ??= Col(row, idx, "cons"); alt.By ??= Col(row, idx, "proposed_by");
                    alt.At = NormalizeDate(Col(row, idx, "proposed_at")) ?? alt.At; alt.OutcomeText ??= Col(row, idx, "outcome");
                    if (alt.Summary.Length == 0) alt.Summary = Col(row, idx, "summary") ?? "";
                }
            }
        }
        foreach (var q in raws)
        {
            q.Alts = [.. q.Alts.Where(a => a.Summary.Length > 0).GroupBy(a => a.Letter).Select(g => g.First()).OrderBy(a => a.Letter, StringComparer.Ordinal)];
            q.Hash = Hash12([q.Question, q.Answer, q.AskedAt, q.AskedBy, q.AnsweredAt, q.AnsweredBy, q.StatusText, q.Refs,
                .. q.Alts.SelectMany(a => new[] { a.Letter, a.Summary, a.Pros, a.Cons, a.OutcomeText })]);
        }
        return raws;
    }

    // ---- 取り込み ----
    /// <param name="fileName">ファイル名のみ（フォルダは台帳に書かない）。</param>
    public static QaImportResult Plan(LedgerSnapshot snap, QaProfile profile, IReadOnlyList<QaTable> tables, string fileName, QSourceKind kind, OpContext ctx)
    {
        var warnings = new List<string>();
        var raws = ReadRaw(profile, tables, kind == QSourceKind.Csv, warnings);
        var yymm = LedgerOps.YyMm(ctx.Now);
        var next = IdAllocator.Next(snap, 'Q', yymm);
        long last = next - 1;
        var today = ctx.Now.ToString("yyyy-MM-dd");

        bool SameSource(Discussion q, RawQ r) => q.Source is { } s && s.Kind == kind && s.File == fileName && s.Sheet == r.Sheet && s.No == r.No;
        var existing = raws.ToDictionary(r => (r.Sheet, r.No), r => snap.Discussions.Values.FirstOrDefault(q => SameSource(q, r)));
        var ids = new Dictionary<(string, string), string>();
        foreach (var r in raws)
            ids[(r.Sheet, r.No)] = existing[(r.Sheet, r.No)]?.Id ?? IdAllocator.Format('Q', yymm, ++last);

        var created = new List<Discussion>(); var updated = new List<Discussion>(); int skipped = 0, altCount = 0;
        var known = snap.PresentIds;
        foreach (var r in raws)
        {
            var ex = existing[(r.Sheet, r.No)];
            var where = $"{r.Sheet} No {r.No}";
            if (ex is not null && ex.Source?.Hash == r.Hash) { skipped++; continue; }
            var id = ids[(r.Sheet, r.No)];

            // ---- 状態 ----
            QStatus? status = null;
            if (r.StatusText is null) warnings.Add($"{where}: 状態が読めません（空、または数式の保存値が無い）。「未回答」にしました");
            else if (Jp.TryParse<QStatus>(r.StatusText, out var js)) status = js;
            else if (profile.StatusMap.TryGetValue(r.StatusText, out var mapped) && Jp.TryParse<QStatus>(mapped, out var ms)) status = ms;
            else if (BuiltinStatus.TryGetValue(r.StatusText, out var bs)) status = bs;
            else warnings.Add($"{where}: 状態「{r.StatusText}」を割り当てられません（設定の status_map で対応づけられます）。「未回答」にしました");
            var st = status ?? QStatus.Unanswered;

            // ---- 案と決定 ----
            var alts = r.Alts.Select(a => (A: a, Id: $"{id}-{a.Letter}", Out: ParseOutcome(a.OutcomeText))).ToList();
            string? adopted = null;
            if (st == QStatus.Decided)
            {
                var byOutcome = alts.Where(a => a.Out.Outcome == Outcome.Adopted).ToList();
                if (byOutcome.Count == 1) adopted = byOutcome[0].Id;
                else if (r.Answer is { } ans && (AdoptedRx().Match(ans) is { Success: true } am ? am : AdoptedAnyRx().Match(ans)) is { Success: true } m2 && alts.FirstOrDefault(a => a.A.Letter == m2.Groups[1].Value) is { A: not null } hit) adopted = hit.Id;
                if (adopted is null)
                {
                    if (alts.Count == 0) { warnings.Add($"{where}: 状態は決定ですが案がないので「回答済み（決定不要）」にしました"); st = QStatus.Answered; }
                    else { warnings.Add($"{where}: 状態は決定ですが採用した案を読み取れませんでした。「案提示・決定待ち」にしました（`trace qa decide` で採用案を決められます）"); st = QStatus.Proposed; }
                }
            }
            var alternatives = alts.Select(a =>
            {
                var oc = st == QStatus.Decided ? (a.Id == adopted ? Outcome.Adopted : Outcome.Rejected) : Outcome.Open;
                return new Alternative
                {
                    Id = a.Id, Summary = a.A.Summary, Pros = a.A.Pros, Cons = a.A.Cons, ProposedBy = a.A.By, ProposedAt = NormalizeDate(a.A.At), Outcome = oc,
                    RejectedReason = oc == Outcome.Rejected ? a.Out.Reason ?? $"他の案を採用（{adopted}）" : null,
                };
            }).ToList();
            altCount += alternatives.Count;

            // ---- 関連 ID ----
            var refs = new List<QRef>();
            foreach (var m in IdRx().Matches(r.Refs ?? "").Select(x => x.Value).Distinct())
            {
                if (known.Contains(m) || snap.Features.ContainsKey(m) || snap.TestItems.ContainsKey(m)) refs.Add(new QRef(m, Certainty.Confirmed, RefBasis.ExcelColumn));
                else warnings.Add($"{where}: 関連 ID {m} が台帳にありません（取り込みませんでした）");
            }

            var parent = r.ParentNo is { } pn && ids.TryGetValue((r.Sheet, pn), out var pid) ? pid : null;
            if (r.ParentNo is not null && parent is null) warnings.Add($"{where}: 派生元の質問 {r.ParentNo} が見つかりません");
            var source = new QSource(kind, fileName, r.Sheet, r.Row, r.No, r.Hash);
            var asked = r.AskedBy is null && r.AskedAt is null ? null : new PersonAt(r.AskedBy, r.AskedAt);
            var answered = r.AnsweredBy is null && r.AnsweredAt is null ? null : new PersonAt(r.AnsweredBy, r.AnsweredAt);

            if (ex is null)
            {
                var d = new Discussion
                {
                    Id = id, Title = Title(r.Question, r.No), Question = r.Question, Asked = asked, Answer = r.Answer, Answered = answered, Status = st, Parent = parent, Source = source,
                    Alternatives = alternatives, Refs = refs, Created = ctx.Stamp,
                    Decision = adopted is null ? null : new QDecision(adopted, r.AnsweredBy ?? "不明", r.AnsweredAt ?? r.AskedAt ?? today, null),
                    Deferred = st == QStatus.Deferred ? new Deferred(null, "元の表の状態が「保留」") : null,
                    WithdrawnReason = st == QStatus.Withdrawn ? "元の表の状態が「取り下げ」" : null,
                    History = [new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(st), Cause = HistoryCause.Import, Ref = $"op:{ctx.OpId}", Reason = $"取り込み（{fileName}）" }],
                };
                created.Add(d);
            }
            else
            {
                // 再取り込みで内容が変わった: 元の表の変更を反映し、人が確かめるまで要確認にする。人が決めた状態・案は壊さない
                var history = ex.History.ToList();
                var newStatus = ex.Status;
                var simple = st is QStatus.Unanswered or QStatus.Proposed or QStatus.Answered;
                if (st != ex.Status)
                {
                    if (simple && ex.Status is not QStatus.Decided) { newStatus = st; history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(ex.Status), To = Jp.Name(st), Cause = HistoryCause.Import, Ref = $"op:{ctx.OpId}", Reason = $"元の表の状態が変わりました（{fileName}）" }); }
                    else warnings.Add($"{where}: 元の表の状態が「{Jp.Name(st)}」に変わりましたが、{id} の状態「{Jp.Name(ex.Status)}」は手動で直してください（決定・保留・取り下げは取り込みでは書き換えません）");
                }
                var mergedRefs = ex.Refs.Concat(refs.Where(x => ex.Refs.All(e => e.To != x.To))).ToList();
                updated.Add(ex with
                {
                    Question = r.Question, Answer = r.Answer, Asked = asked ?? ex.Asked, Answered = answered ?? ex.Answered, Status = newStatus, Refs = mergedRefs,
                    Source = source, Updated = ctx.Stamp, History = history, NeedsReview = new NeedsReview("元の表の内容が変わりました", ctx.At),
                });
            }
        }
        return new QaImportResult(created, updated, skipped, warnings, last, altCount);
    }
}
