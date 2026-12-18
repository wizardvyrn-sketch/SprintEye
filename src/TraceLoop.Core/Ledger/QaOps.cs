using TraceLoop.Core.Import;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Ledger;

/// <summary>協議事項 Q の取り込み・決定・紐づけ（spec 04 §4.4）。人の 1 つの決定 = 1 トランザクション。</summary>
public static class QaOps
{
    /// <summary>表の取り込み。新しい Q を作り、変わった Q を更新する（変わっていないものは何もしない）。すべて 1 回の書き込みで確定する。</summary>
    public static QaImportResult Import(LedgerSession session, QaProfile profile, IReadOnlyList<QaTable> tables, string fileName, QSourceKind kind) =>
        session.Run(LogOpType.QaImport, (snap, ctx) =>
        {
            var result = QaImporter.Plan(snap, profile, tables, fileName, kind, ctx);
            var plan = new OpPlan();
            foreach (var q in result.Created.Concat(result.Updated)) plan.Put(q);
            if (result.Created.Count > 0) plan.Put(IdAllocator.Advance(snap, 'Q', LedgerOps.YyMm(ctx.Now), result.LastSerial));
            return (plan, result);
        });

    /// <summary>採用する案を決める（<c>trace qa decide</c>）。案の採否と決定を書き、状態を「決定」にする。決定済みの Q のやり直しは、採用案を変える形で許す（履歴に残る）。</summary>
    public static Discussion Decide(LedgerSession session, string qId, string altLetterOrId, string? by, string? at, string? note) =>
        session.Run(LogOpType.QaDecide, (snap, ctx) =>
        {
            if (!snap.Discussions.TryGetValue(qId, out var q)) throw new LedgerRequestException($"協議事項が台帳にありません: {qId}");
            if (q.Status is QStatus.Withdrawn) throw new LedgerRequestException($"{qId} は取り下げ済みです");
            var altId = Ids.Alt.IsMatch(altLetterOrId) ? altLetterOrId : $"{qId}-{altLetterOrId.Trim().ToUpperInvariant()}";
            if (q.Alternatives.All(a => a.Id != altId)) throw new LedgerRequestException($"{qId} に案 {altId} がありません（案: {string.Join("・", q.Alternatives.Select(a => a.Id[(a.Id.LastIndexOf('-') + 1)..]))}）");
            var when = string.IsNullOrWhiteSpace(at) ? ctx.Now.ToString("yyyy-MM-dd") : QaImporter.NormalizeDate(at) ?? throw new LedgerRequestException($"日付の形が正しくありません: {at}（例 2026-11-08）");
            var alts = q.Alternatives.Select(a => a.Id == altId
                ? a with { Outcome = Outcome.Adopted, RejectedReason = null }
                : a with { Outcome = Outcome.Rejected, RejectedReason = a.Outcome == Outcome.Rejected && a.RejectedReason is not null ? a.RejectedReason : $"他の案を採用（{altId}）" }).ToList();
            var history = q.History.ToList();
            if (q.Status != QStatus.Decided) history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(q.Status), To = Jp.Name(QStatus.Decided), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"採用: {altId}" });
            else if (q.Decision?.Alternative != altId) history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "decision", From = q.Decision?.Alternative, To = altId, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = "決め直し" });
            var next = q with
            {
                Status = QStatus.Decided, Alternatives = alts, Deferred = null, WithdrawnReason = null, NeedsReview = null, Updated = ctx.Stamp, History = history,
                Decision = new QDecision(altId, string.IsNullOrWhiteSpace(by) ? ctx.User : by.Trim(), when, string.IsNullOrWhiteSpace(note) ? null : note.Trim()),
            };
            var plan = new OpPlan();
            plan.Put(next);
            // 決定を別の案に変えたら、旧案を decided_by に持つアイテムを新しい案に付け替える（台帳を食い違わせない）。状態は変えず、履歴に「決定が変わった」と残す。
            // 確かめ直すまで、点検が S_DECISION_CHANGED で知らせる（trace item reconfirm）
            if (q.Status == QStatus.Decided && q.Decision?.Alternative is { } oldAlt && oldAlt != altId)
                foreach (var cr in snap.ChangeRequests.Values.Where(c => c.Items.Any(i => i.DecidedBy == oldAlt)).OrderBy(c => c.Id, StringComparer.Ordinal))
                    plan.Put(cr with
                    {
                        Updated = ctx.Stamp,
                        Items = [.. cr.Items.Select(i => i.DecidedBy != oldAlt ? i : i with
                        {
                            DecidedBy = altId,
                            History = [.. i.History, new HistoryEntry { At = ctx.At, By = ctx.User, Field = "decided_by", From = oldAlt, To = altId, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"{DecisionChangedReason}（{qId}）。確かめ直しが必要" }],
                        })],
                    });
            return (plan, next);
        });

    // ---- 案の無い協議（または決める前）の扱い。spec 04 §4.4（0.57A）。1 つの扱い = 1 トランザクション ----

    static HistoryEntry StatusEntry(OpContext ctx, QStatus from, QStatus to, string reason) =>
        new() { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(from), To = Jp.Name(to), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = reason };

    static Discussion Find(LedgerSnapshot snap, string qId) =>
        snap.Discussions.TryGetValue(qId, out var q) ? q : throw new LedgerRequestException($"協議事項が台帳にありません: {qId}");

    static string Today(OpContext ctx) => ctx.Now.ToString("yyyy-MM-dd");

    static string Date(OpContext ctx, string? at, string what = "日付") =>
        string.IsNullOrWhiteSpace(at) ? Today(ctx) : QaImporter.NormalizeDate(at) ?? throw new LedgerRequestException($"{what}の形が正しくありません: {at}（例 2026-11-08）");

    static Discussion Put(LedgerSession session, LogOpType type, string qId, Func<Discussion, OpContext, Discussion> change) =>
        session.Run(type, (snap, ctx) =>
        {
            var next = change(Find(snap, qId), ctx) with { Updated = ctx.Stamp };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    public const string ProceedReason = "追加回答なしで進める";
    /// <summary>決定が変わって decided_by を付け替えたときの、履歴の理由の頭。点検（S_DECISION_CHANGED）と確かめ直し（trace item reconfirm）が見分けに使う。</summary>
    public const string DecisionChangedReason = "決定が変わった";

    /// <summary>この案を <c>decided_by</c> に持つ開発アイテムの ID（決定を変えたときに付け替わるもの）。</summary>
    public static List<string> DependentsOf(LedgerSnapshot snap, string altId) =>
        [.. snap.ChangeRequests.Values.SelectMany(c => c.Items).Where(i => i.DecidedBy == altId).Select(i => i.Id).Order(StringComparer.Ordinal)];

    /// <summary>
    /// 回答を記録する（<c>trace qa answer</c>）。案が無い協議は「回答済み（決定不要）」になる。案がある協議は回答の文だけ書き、
    /// 状態は「案提示・決定待ち」（未回答だったとき）のままにして、どの案にするかは <see cref="Decide"/> で決める。決定済み・取り下げ済みには使えない。
    /// </summary>
    public static Discussion Answer(LedgerSession session, string qId, string answer, string? by, string? at) =>
        Put(session, LogOpType.QaAnswer, qId, (q, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(answer)) throw new LedgerRequestException("回答の文を入力してください");
            if (q.Status is QStatus.Decided or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} は{Jp.Name(q.Status)}なので回答を書き換えられません（決め直しは trace qa decide）");
            var to = q.Alternatives.Count == 0 ? QStatus.Answered : q.Status is QStatus.Unanswered or QStatus.Deferred ? QStatus.Proposed : q.Status;
            var history = q.History.ToList();
            if (to != q.Status) history.Add(StatusEntry(ctx, q.Status, to, "回答を記録"));
            else history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "answer", From = q.Answer is null ? null : "あり", To = "あり", Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = "回答を更新" });
            return q with { Answer = answer.Trim(), Answered = new PersonAt(string.IsNullOrWhiteSpace(by) ? ctx.User : by.Trim(), Date(ctx, at, "回答の日付")), Status = to, Deferred = null, NeedsReview = null, History = history };
        });

    /// <summary>
    /// 追加の回答なしで進める（<c>trace qa proceed</c>）[仮案-45]。決めることが無い（案が無い）協議を「回答済み（決定不要）」にして、理由を履歴に残す。
    /// 案がある協議には使えない（案を決めるか、取り下げる）。
    /// </summary>
    public static Discussion Proceed(LedgerSession session, string qId, string? reason) =>
        Put(session, LogOpType.QaProceed, qId, (q, ctx) =>
        {
            if (q.Status is QStatus.Decided or QStatus.Withdrawn or QStatus.Answered) throw new LedgerRequestException($"{qId} はすでに{Jp.Name(q.Status)}です");
            if (q.Alternatives.Count > 0) throw new LedgerRequestException($"{qId} には案があります。採用案を決めるか、取り下げてください");
            var why = string.IsNullOrWhiteSpace(reason) ? ProceedReason : $"{ProceedReason}: {reason.Trim()}";
            return q with { Status = QStatus.Answered, Deferred = null, NeedsReview = null, History = [.. q.History, StatusEntry(ctx, q.Status, QStatus.Answered, why)] };
        });

    /// <summary>保留にする（<c>trace qa defer</c>）。理由は必須。いつまでかは任意（日付）。保留は未決とは別に数える。</summary>
    public static Discussion Defer(LedgerSession session, string qId, string reason, string? until) =>
        Put(session, LogOpType.QaDefer, qId, (q, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("保留の理由を入力してください");
            if (q.Status is QStatus.Decided or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} はすでに{Jp.Name(q.Status)}です");
            var when = string.IsNullOrWhiteSpace(until) ? null : QaImporter.NormalizeDate(until) ?? throw new LedgerRequestException($"いつまでの日付の形が正しくありません: {until}（例 2026-12-01）");
            var history = q.History.ToList();
            if (q.Status != QStatus.Deferred) history.Add(StatusEntry(ctx, q.Status, QStatus.Deferred, "保留: " + reason.Trim()));
            else history.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "deferred", From = q.Deferred?.Until, To = when, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = "保留の理由・期限を更新: " + reason.Trim() });
            return q with { Status = QStatus.Deferred, Deferred = new Deferred(when, reason.Trim()), History = history };
        });

    /// <summary>取り下げる（<c>trace qa withdraw</c>）。質問自体が不要になったとき。理由は必須。決定済みは取り下げられない（決め直す）。</summary>
    public static Discussion Withdraw(LedgerSession session, string qId, string reason) =>
        Put(session, LogOpType.QaWithdraw, qId, (q, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("取り下げの理由を入力してください");
            if (q.Status is QStatus.Decided or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} はすでに{Jp.Name(q.Status)}です");
            return q with { Status = QStatus.Withdrawn, WithdrawnReason = reason.Trim(), Deferred = null, NeedsReview = null, History = [.. q.History, StatusEntry(ctx, q.Status, QStatus.Withdrawn, "取り下げ: " + reason.Trim())] };
        });

    /// <summary>
    /// 再協議に戻す（<c>trace qa reopen</c>）[仮案-46]。取り下げた協議・保留中の協議を未決に戻す。案が無ければ「未回答」、案があれば「案提示・決定待ち」。
    /// 理由は必須（履歴に残る）。取り下げの理由・保留の期限は消え、回答の文と案は残る。取り下げたときに解除したアイテムの待ちは戻さない（<see cref="Wait"/> で結び直す）。
    /// </summary>
    public static Discussion Reopen(LedgerSession session, string qId, string reason) =>
        Put(session, LogOpType.QaReopen, qId, (q, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new LedgerRequestException("再協議の理由を入力してください");
            if (q.Status is not (QStatus.Withdrawn or QStatus.Deferred)) throw new LedgerRequestException($"{qId} は「{Jp.Name(q.Status)}」なので再協議に戻せません（取り下げ・保留の協議だけ）");
            var to = q.Alternatives.Count > 0 ? QStatus.Proposed : QStatus.Unanswered;
            return q with { Status = to, Deferred = null, WithdrawnReason = null, History = [.. q.History, StatusEntry(ctx, q.Status, to, "再協議: " + reason.Trim())] };
        });

    // ---- 協議どうしの関連と、新しい協議（0.60A、段階 B）[仮案-48] ----

    static HistoryEntry RelatedEntry(OpContext ctx, string? from, string to, string? reason) =>
        new() { At = ctx.At, By = ctx.User, Field = "related", From = from, To = to, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = reason };

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    static IReadOnlyList<QRelated> Upsert(IReadOnlyList<QRelated> list, QRelated x) => [.. list.Where(r => r.To != x.To), x];

    /// <summary>関連を記録する（<c>trace qa relate</c>）。種類は「関連」「関係なし」だけ（付随解決・重複は <see cref="ResolveBy"/>）。相手は協議か機能。同じ相手は上書き（履歴に残る）。点検は、<c>at</c> より後に相手の決定が出るまで、同じ確認を促さない。</summary>
    public static Discussion Relate(LedgerSession session, string qId, string toId, RelatedKind kind, string? note) =>
        session.Run(LogOpType.QaRelate, (snap, ctx) =>
        {
            if (kind is not (RelatedKind.Related or RelatedKind.NotRelated)) throw new LedgerRequestException("付随解決・重複は、協議を結論済みにする操作（trace qa resolve-by）で記録します");
            var q = Find(snap, qId);
            if (toId == qId) throw new LedgerRequestException("関連の相手が自分自身です");
            if (!snap.Discussions.ContainsKey(toId) && !snap.Features.ContainsKey(toId)) throw new LedgerRequestException($"関連の相手が台帳にありません（協議 Q か機能 F）: {toId}");
            var old = q.Related.FirstOrDefault(r => r.To == toId);
            var next = q with
            {
                Related = Upsert(q.Related, new QRelated(toId, kind, ctx.User, ctx.At, Clean(note))), Updated = ctx.Stamp,
                History = [.. q.History, RelatedEntry(ctx, old is null ? null : Jp.Name(old.Kind), Jp.Name(kind), $"{toId}{(Clean(note) is { } n ? ": " + n : "")}")],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>
    /// 別の協議の結論で解決する（<c>trace qa resolve-by</c>）。<b>付随解決</b>: 相手が決定・回答済みで、この協議に案が無いとき、この協議を「回答済み（決定不要）」にする。
    /// <b>重複</b>: 相手と同じ問いとして、この協議を取り下げる。どちらも関連（<see cref="QRelated"/>）を一緒に記録する（1 トランザクション）。
    /// </summary>
    public static Discussion ResolveBy(LedgerSession session, string qId, string byId, RelatedKind kind, string? note) =>
        session.Run(LogOpType.QaResolveBy, (snap, ctx) =>
        {
            if (kind is not (RelatedKind.ResolvedBy or RelatedKind.Duplicate)) throw new LedgerRequestException("付随解決・重複のどちらかを指定してください");
            var q = Find(snap, qId);
            if (byId == qId) throw new LedgerRequestException("相手が自分自身です");
            if (!snap.Discussions.TryGetValue(byId, out var by)) throw new LedgerRequestException($"協議事項が台帳にありません: {byId}");
            if (q.Status is QStatus.Decided or QStatus.Answered or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} はすでに「{Jp.Name(q.Status)}」です");
            QStatus to;
            string reason;
            if (kind == RelatedKind.ResolvedBy)
            {
                if (by.Status is not (QStatus.Decided or QStatus.Answered)) throw new LedgerRequestException($"{byId} は「{Jp.Name(by.Status)}」なので、付随解決の根拠にできません（決定・回答済みの協議だけ）");
                if (q.Alternatives.Count > 0) throw new LedgerRequestException($"{qId} には案があります。採用案を決めるか取り下げてください（関連として記録はできます: trace qa relate）");
                to = QStatus.Answered; reason = $"付随解決: {byId}";
            }
            else
            {
                if (by.Status == QStatus.Withdrawn) throw new LedgerRequestException($"{byId} は取り下げ済みなので、重複の根拠にできません");
                to = QStatus.Withdrawn; reason = $"重複: {byId}";
            }
            if (Clean(note) is { } n) { reason += $"（{n}）"; }
            var old = q.Related.FirstOrDefault(r => r.To == byId);
            var next = q with
            {
                Status = to, Related = Upsert(q.Related, new QRelated(byId, kind, ctx.User, ctx.At, Clean(note))), Deferred = null, NeedsReview = null,
                WithdrawnReason = to == QStatus.Withdrawn ? reason : null, Updated = ctx.Stamp,
                History = [.. q.History, StatusEntry(ctx, q.Status, to, reason), RelatedEntry(ctx, old is null ? null : Jp.Name(old.Kind), Jp.Name(kind), byId)],
            };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>新しい協議を起こす（<c>trace qa add</c>）。決定・回答から新たな事項が出たとき。派生なら <paramref name="parent"/> に元の協議を、関係する機能を <paramref name="refs"/> に。状態は「未回答」。</summary>
    public static Discussion Add(LedgerSession session, string title, string? question, string? parent, IReadOnlyList<string>? refs) =>
        session.Run(LogOpType.QaAdd, (snap, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(title)) throw new LedgerRequestException("協議の見出しを入力してください");
            if (parent is not null && !snap.Discussions.ContainsKey(parent)) throw new LedgerRequestException($"派生元の協議が台帳にありません: {parent}");
            var rs = new List<QRef>();
            foreach (var f in (refs ?? []).Distinct())
            {
                if (!snap.Features.ContainsKey(f) && !snap.TestItems.ContainsKey(f)) throw new LedgerRequestException($"関係する機能・検査事項が台帳にありません: {f}");
                rs.Add(new QRef(f, Certainty.Confirmed, RefBasis.Manual));
            }
            var yymm = LedgerOps.YyMm(ctx.Now);
            var n = IdAllocator.Next(snap, 'Q', yymm);
            var q = new Discussion
            {
                Id = IdAllocator.Format('Q', yymm, n), Title = title.Trim(), Question = Clean(question), Asked = new PersonAt(ctx.User, Today(ctx)), Status = QStatus.Unanswered,
                Parent = parent, Source = new QSource(QSourceKind.Manual, null, null, null, null, null), Refs = rs, Created = ctx.Stamp,
                History = [StatusEntry(ctx, QStatus.Unanswered, QStatus.Unanswered, parent is null ? "新しい協議" : $"新しい協議（{parent} から派生）")],
            };
            var plan = new OpPlan();
            plan.Put(q);
            plan.Put(IdAllocator.Advance(snap, 'Q', yymm, n));
            return (plan, q);
        });

    // ---- 決定の反映（0.61A、段階 C）[仮案-49] ----

    /// <summary>
    /// 決定を反映する開発アイテムを足す（<c>trace qa reflect</c>）。決定済みの協議の採用案を <c>decided_by</c> に持つ、未着手の「変更箇所」アイテム。
    /// 変更要求は、協議に結び付いた終わっていないものから選ぶ（1 つなら省略可）。すでに反映するアイテムがあるときは足さない。要約の既定は採用案の文。
    /// </summary>
    public static DevItem Reflect(LedgerSession session, string qId, string? crId, string? summary) =>
        session.Run(LogOpType.QaReflect, (snap, ctx) =>
        {
            var q = Find(snap, qId);
            if (q.Status != QStatus.Decided || q.Decision is not { } dc) throw new LedgerRequestException($"{qId} は「{Jp.Name(q.Status)}」です（決定済みの協議だけ反映できます）");
            var alt = q.Alternatives.First(a => a.Id == dc.Alternative);
            var existing = DependentsOf(snap, alt.Id);
            if (existing.Count > 0) throw new LedgerRequestException($"{alt.Id} を反映するアイテムがすでにあります: {string.Join("・", existing)}");
            var live = snap.ChangeRequests.Values.Where(c => c.Questions.Contains(qId) && c.Status is not (CrStatus.Done or CrStatus.Cancelled)).OrderBy(c => c.Id, StringComparer.Ordinal).ToList();
            ChangeRequest cr;
            if (crId is not null)
                cr = live.FirstOrDefault(c => c.Id == crId) ?? throw new LedgerRequestException($"{crId} は、{qId} に結び付いた終わっていない変更要求ではありません");
            else if (live.Count == 1) cr = live[0];
            else throw new LedgerRequestException(live.Count == 0 ? $"{qId} は、終わっていない変更要求に結び付いていません（trace qa link）" : $"{qId} は複数の変更要求に結び付いています（{string.Join("・", live.Select(c => c.Id))}）。--cr で指定してください");
            var feature = q.Refs.Select(r => r.To).Where(id => snap.Features.ContainsKey(id)).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
            var text = Clean(summary) ?? $"決定（{alt.Id[(alt.Id.LastIndexOf('-') + 1)..]} 案）を反映する: {alt.Summary}";
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*[\r\n]+\s*", " ");   // 要約は 1 行
            if (text.Length > 120) text = text[..120] + "…";
            var n = cr.Items.Select(i => int.TryParse(i.Id[(i.Id.LastIndexOf('-') + 1)..], out var v) ? v : 0).DefaultIfEmpty(0).Max() + 1;
            var item = new DevItem
            {
                Id = $"{cr.Id}-{n:D2}", Kind = ItemKind.Change, Summary = text, Function = feature, Status = ItemStatus.NotStarted, DecidedBy = alt.Id, Created = ctx.Stamp,
                History =
                [
                    new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = null, To = Jp.Name(ItemStatus.NotStarted), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"決定を反映（{qId}）" },
                    new HistoryEntry { At = ctx.At, By = ctx.User, Field = "decided_by", From = null, To = alt.Id, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"決定を反映（{qId}）" },
                ],
            };
            var plan = new OpPlan();
            plan.Put(cr with { Items = [.. cr.Items, item], Updated = ctx.Stamp });
            return (plan, item);
        });

    /// <summary>案を足す（<c>trace qa alt-add</c>）。次の記号（A, B, …）を付け、状態は「案提示・決定待ち」にする。決定済み・取り下げ済みには足せない。</summary>
    public static Alternative AddAlternative(LedgerSession session, string qId, string summary, string? pros, string? cons, string? by = null)
    {
        Alternative? added = null;
        Put(session, LogOpType.QaAlt, qId, (q, ctx) =>
        {
            if (string.IsNullOrWhiteSpace(summary)) throw new LedgerRequestException("案の内容を入力してください");
            if (q.Status is QStatus.Decided or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} は{Jp.Name(q.Status)}なので案を足せません");
            var used = q.Alternatives.Select(a => a.Id[(a.Id.LastIndexOf('-') + 1)..]).Where(s => s.Length == 1).Select(s => s[0]).ToList();
            var letter = used.Count == 0 ? 'A' : (char)(used.Max() + 1);
            if (letter > 'Z' || q.Alternatives.Any(a => a.Id == $"{qId}-{letter}")) throw new LedgerRequestException($"{qId} にはこれ以上案を足せません");
            added = new Alternative
            {
                Id = $"{qId}-{letter}", Summary = summary.Trim(), Pros = string.IsNullOrWhiteSpace(pros) ? null : pros.Trim(), Cons = string.IsNullOrWhiteSpace(cons) ? null : cons.Trim(),
                ProposedBy = string.IsNullOrWhiteSpace(by) ? ctx.User : by.Trim(), ProposedAt = Today(ctx),
            };
            var history = q.History.ToList();
            var to = q.Status is QStatus.Unanswered or QStatus.Deferred or QStatus.Answered ? QStatus.Proposed : q.Status;
            if (to != q.Status) history.Add(StatusEntry(ctx, q.Status, to, $"案 {letter} を追加"));
            return q with { Alternatives = [.. q.Alternatives, added], Status = to, Deferred = null, History = history };
        });
        return added!;
    }

    /// <summary>変更要求に協議事項を結び付ける（<c>C.questions</c>。C ↔ Q のつながりはここだけに持つ。03 章 §3.6.6）。</summary>
    public static ChangeRequest Link(LedgerSession session, string crId, string qId) =>
        session.Run(LogOpType.QaLink, (snap, ctx) =>
        {
            if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new LedgerRequestException($"変更要求が台帳にありません: {crId}");
            if (!snap.Discussions.ContainsKey(qId)) throw new LedgerRequestException($"協議事項が台帳にありません: {qId}");
            if (cr.Questions.Contains(qId)) throw new LedgerRequestException($"{crId} はすでに {qId} と結び付いています");
            var next = cr with { Questions = [.. cr.Questions, qId], Updated = ctx.Stamp };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });

    /// <summary>
    /// 協議の結論を、止めていたアイテムへ反映する（解除漏れの解消）。結論の出た協議（決定・回答済み・取り下げ）だけを <c>waiting_for</c> から外す。
    /// 決定した協議は採用した案を <c>decided_by</c> に書く（回答済み・取り下げでは書かない）。
    /// 待ちが無くなったアイテムは「協議待ち」から「未着手」に戻す（履歴に残る）。<paramref name="itemId"/>・<paramref name="qId"/> で範囲を絞れる（省略時は全部）。解除したアイテムの ID を返す。
    /// </summary>
    public static IReadOnlyList<string> Release(LedgerSession session, string? itemId = null, string? qId = null) =>
        session.Run(LogOpType.QaRelease, (snap, ctx) =>
        {
            var released = new List<string>(); var plan = new OpPlan();
            foreach (var cr in snap.ChangeRequests.Values.OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                var changed = false;
                var items = cr.Items.Select(i =>
                {
                    if (itemId is not null && i.Id != itemId) return i;
                    var done = i.WaitingFor.Where(q => (qId is null || q == qId) && snap.Discussions.TryGetValue(q, out var d) && d.Status is QStatus.Decided or QStatus.Answered or QStatus.Withdrawn).ToList();
                    if (done.Count == 0) return i;
                    changed = true; released.Add(i.Id);
                    var rest = i.WaitingFor.Except(done).ToList();
                    var decided = done.Select(q => snap.Discussions[q]).FirstOrDefault(d => d.Status == QStatus.Decided);
                    var alt = decided?.Decision!.Alternative ?? i.DecidedBy;
                    var h = i.History.ToList();
                    if (decided is not null) h.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "decided_by", From = i.DecidedBy, To = alt, Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"協議の決定を反映（{string.Join("・", done)}）" });
                    var toStart = rest.Count == 0 && i.Status == ItemStatus.Waiting;
                    if (toStart) h.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(ItemStatus.Waiting), To = Jp.Name(ItemStatus.NotStarted), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = decided is not null ? "協議が決定したので待ちを解除" : $"協議が結論（回答済み・取り下げ）になったので待ちを解除（{string.Join("・", done)}）" });
                    return i with { WaitingFor = rest, DecidedBy = alt, Status = toStart ? ItemStatus.NotStarted : i.Status, History = h };
                }).ToList();
                if (changed) plan.Put(cr with { Items = items, Updated = ctx.Stamp });
            }
            if (released.Count == 0) throw new LedgerRequestException("解除できるアイテムがありません（結論の出た協議で止まっているアイテムが無い）");
            return (plan, (IReadOnlyList<string>)released);
        });

    /// <summary>開発アイテムを「協議待ち」にして、止めている協議事項を結び付ける（<c>waiting_for</c>）。決定済みの Q には付けられない（解除漏れの元）。</summary>
    public static ChangeRequest Wait(LedgerSession session, string itemId, string qId) =>
        session.Run(LogOpType.QaWait, (snap, ctx) =>
        {
            if (!Ids.Item.IsMatch(itemId)) throw new LedgerRequestException($"開発アイテムの ID の形が正しくありません（例 C2611_004-01）: {itemId}");
            var crId = Ids.ParentOfItem(itemId);
            if (!snap.ChangeRequests.TryGetValue(crId, out var cr) || cr.Items.All(i => i.Id != itemId)) throw new LedgerRequestException($"開発アイテムが台帳にありません: {itemId}");
            if (!snap.Discussions.TryGetValue(qId, out var q)) throw new LedgerRequestException($"協議事項が台帳にありません: {qId}");
            if (q.Status is QStatus.Decided or QStatus.Answered or QStatus.Withdrawn) throw new LedgerRequestException($"{qId} は{Jp.Name(q.Status)}なので、待ちの根拠にできません");
            var items = cr.Items.Select(i =>
            {
                if (i.Id != itemId) return i;
                if (i.Status is ItemStatus.Implemented or ItemStatus.Tested or ItemStatus.Verified or ItemStatus.OutOfScope) throw new LedgerRequestException($"{itemId} は「{Jp.Name(i.Status)}」なので協議待ちにできません");
                var h = i.History.ToList();
                if (i.Status != ItemStatus.Waiting) h.Add(new HistoryEntry { At = ctx.At, By = ctx.User, Field = "status", From = Jp.Name(i.Status), To = Jp.Name(ItemStatus.Waiting), Cause = HistoryCause.Manual, Ref = $"op:{ctx.OpId}", Reason = $"協議待ち（{qId}）" });
                return i with { Status = ItemStatus.Waiting, WaitingFor = i.WaitingFor.Contains(qId) ? i.WaitingFor : [.. i.WaitingFor, qId], History = h };
            }).ToList();
            var next = cr with { Items = items, Updated = ctx.Stamp, Questions = cr.Questions.Contains(qId) ? cr.Questions : [.. cr.Questions, qId] };
            var plan = new OpPlan();
            plan.Put(next);
            return (plan, next);
        });
}
