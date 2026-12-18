using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Core.Import;

/// <summary>取り込みで台帳に足した（または、すでにあって飛ばした）記録 1 件。<c>Kind</c> は 機能／変更要求／アイテム／協議。</summary>
public sealed record ImportedRef(string Kind, string Key, string Id, string Label);

/// <summary>取り込みの結果。<see cref="Plan"/> は書く内容（dry-run では書かずに件数だけ見る）。</summary>
public sealed record ImportResult(OpPlan Plan, IReadOnlyList<ImportedRef> Created, IReadOnlyList<ImportedRef> Skipped)
{
    public int CreatedOf(string kind) => Created.Count(c => c.Kind == kind);
    public int SkippedOf(string kind) => Skipped.Count(c => c.Kind == kind);
}

/// <summary>
/// 取り込みファイルを台帳に反映する（spec 04 §4.7）。1 回の取り込み = 1 トランザクション（全部書くか、何も書かないか）。
/// 同じ key の記録がすでに台帳にあれば<b>上書きしない</b>（人が台帳で直した内容を守る）。変更要求がすでにあれば、台帳にない key のアイテムだけ足す。
/// 履歴の cause は「取り込み」。取り込んだものは下書きで、状態の確定・協議の決定は人が台帳で行う。
/// </summary>
public static class ImportOps
{
    public static ImportResult Apply(LedgerSession session, ImportPackage pkg, string fileName, IReadOnlyDictionary<string, string>? extraPaths = null) =>
        session.Run(LogOpType.Import, (snap, ctx) =>
        {
            var errors = ImportCheck.Run(pkg, fileName, ImportEnv.ForLedger(snap, extraPaths)).Where(x => x.Severity == Severity.Error).ToList();
            if (errors.Count > 0) throw new LedgerRequestException($"取り込みファイルにエラーが {errors.Count} 件あります。何も書きませんでした（`trace import <ファイル> --dry-run` で一覧を確認してください。先頭: {errors[0].Message}）");
            var res = Build(snap, pkg, fileName, ctx);
            return (res.Plan, res);
        });

    /// <summary>書く内容を組み立てる（検査は済んでいる前提。dry-run は台帳を読んだ状態でこれだけを呼ぶ）。</summary>
    public static ImportResult Build(LedgerSnapshot snap, ImportPackage pkg, string fileName, OpContext ctx)
    {
        var yymm = LedgerOps.YyMm(ctx.Now);
        var why = $"取り込み: {fileName}";
        var created = new List<ImportedRef>();
        var skipped = new List<ImportedRef>();
        var plan = new OpPlan();
        HistoryEntry Hist(string field, string to) => new() { At = ctx.At, By = ctx.User, Field = field, From = null, To = to, Cause = HistoryCause.Import, Ref = $"op:{ctx.OpId}", Reason = why };

        static Dictionary<string, string> ByKey<T>(IEnumerable<T> all) where T : Entity
        {
            var m = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in all.OrderBy(e => e.Id, StringComparer.Ordinal)) if (e.ImportKey is { } k) m.TryAdd(k, e.Id);
            return m;
        }
        var fByKey = ByKey(snap.Features.Values);
        var cByKey = ByKey(snap.ChangeRequests.Values);
        var qByKey = ByKey(snap.Discussions.Values);

        long nextF = IdAllocator.Next(snap, 'F', yymm), nextC = IdAllocator.Next(snap, 'C', yymm), nextQ = IdAllocator.Next(snap, 'Q', yymm);
        long startF = nextF, startC = nextC, startQ = nextQ;

        // ---- 機能 ----
        var fid = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var f in pkg.Features)
        {
            if (fByKey.TryGetValue(f.Key, out var existing)) { fid[f.Key] = existing; skipped.Add(new("機能", f.Key, existing, f.Name)); continue; }
            var id = IdAllocator.Format('F', yymm, nextF++);
            fid[f.Key] = id;
            var include = f.Files.Select(p => new Anchor { Root = pkg.Root, File = p, Kind = p.EndsWith('/') ? AnchorKind.Other : AnchorKind.File }).ToList();
            var exclude = f.Exclude.Select(p => new Anchor { Root = pkg.Root, File = p, Kind = p.EndsWith('/') ? AnchorKind.Other : AnchorKind.File }).ToList();
            plan.Put(new Feature
            {
                Id = id, Name = f.Name.Trim(), Summary = Clean(f.Summary), Status = RecordStatus.Active, ImportKey = f.Key, Notes = Clean(f.Notes),
                Origin = new Origin(OriginKind.Manual, ctx.Now.ToString("yyyy-MM-dd"), why),
                Scope = include.Count == 0 && exclude.Count == 0 ? null : new Scope([], include, exclude),
                Doc = f.Docs.Count == 0 ? null : new DocInfo(DocState.Present, f.Docs.Select(x => new DocumentRef(pkg.Root, x.File, x.Section)).ToList()),
                Created = ctx.Stamp, History = [Hist("status", Jp.Name(RecordStatus.Active))],
            });
            created.Add(new("機能", f.Key, id, f.Name));
        }
        string FeatureId(string r) => fid.TryGetValue(r, out var v) ? v : fByKey.TryGetValue(r, out var e) ? e : r;   // このファイルの key・以前の取り込みの key・台帳の機能 ID

        // ---- 協議 ----
        var qid = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var q in pkg.Questions)
        {
            if (qByKey.TryGetValue(q.Key, out var existing)) { qid[q.Key] = existing; skipped.Add(new("協議", q.Key, existing, q.Title)); continue; }
            var id = IdAllocator.Format('Q', yymm, nextQ++);
            qid[q.Key] = id;
            plan.Put(new Discussion
            {
                Id = id, Title = q.Title.Trim(), Question = Clean(q.Question), Asked = q.AskedBy is null ? null : new PersonAt(q.AskedBy, ctx.Now.ToString("yyyy-MM-dd")),
                Status = QStatus.Unanswered, ImportKey = q.Key, Notes = Clean(q.Notes), Source = new QSource(QSourceKind.Manual, null, null, null, null, null),
                Refs = q.Features.Select(FeatureId).Distinct().Select(f => new QRef(f, Certainty.Inferred, null)).ToList(),
                Created = ctx.Stamp, History = [Hist("status", Jp.Name(QStatus.Unanswered))],
            });
            created.Add(new("協議", q.Key, id, q.Title));
        }
        string QuestionId(string r) => qid.TryGetValue(r, out var v) ? v : qByKey.TryGetValue(r, out var e) ? e : r;

        // ---- 変更要求・アイテム ----
        foreach (var c in pkg.Changes)
        {
            DevItem NewItem(ImpItem it, string crId, int n)
            {
                var root = it.Target?.Root ?? pkg.Root;
                return new DevItem
                {
                    Id = $"{crId}-{n:D2}", Kind = it.Kind, Summary = it.Summary.Trim(), Function = it.Feature is null ? null : FeatureId(it.Feature), Status = it.Status,
                    Reason = it.Status == ItemStatus.OutOfScope ? it.Reason!.Trim() : null, ImportKey = it.Key, Notes = Clean(it.Notes),
                    Verified = it.Status == ItemStatus.Verified ? new Verified(ctx.User, ctx.At, VerifyMethod.Cleanup, "取り込み時に整理済みとして記録（動作は確認していない）") : null,
                    Anchor = it.Target is null ? null : new Anchor { Root = root, File = it.Target.File, Kind = it.Target.Kind, Locator = Clean(it.Target.Hint) },
                    Document = it.Document is null ? null : new DocumentRef(root, it.Document.File, it.Document.Section),
                    Created = ctx.Stamp, History = [Hist("status", Jp.Name(it.Status))],
                };
            }

            if (cByKey.TryGetValue(c.Key, out var crId0))
            {
                var cr = snap.ChangeRequests[crId0];
                var have = cr.Items.Where(i => i.ImportKey is not null).Select(i => i.ImportKey!).ToHashSet(StringComparer.Ordinal);
                var closed = cr.Status is CrStatus.Done or CrStatus.Cancelled;
                var items = cr.Items.ToList();
                var n = cr.Items.Select(i => int.TryParse(i.Id[(i.Id.LastIndexOf('-') + 1)..], out var v) ? v : 0).DefaultIfEmpty(0).Max();
                foreach (var it in c.Items)
                {
                    if (closed || have.Contains(it.Key))
                    {
                        var existing = cr.Items.FirstOrDefault(i => i.ImportKey == it.Key);
                        skipped.Add(new("アイテム", it.Key, existing?.Id ?? crId0, it.Summary));
                        continue;
                    }
                    var ni = NewItem(it, crId0, ++n);
                    items.Add(ni);
                    created.Add(new("アイテム", it.Key, ni.Id, it.Summary));
                }
                skipped.Add(new("変更要求", c.Key, crId0, c.Title));
                if (items.Count != cr.Items.Count) plan.Put(cr with { Items = items, Updated = ctx.Stamp });
                continue;
            }

            var id = IdAllocator.Format('C', yymm, nextC++);
            var status = c.Status ?? (c.Items.Count > 0 ? CrStatus.InProgress : CrStatus.Filed);
            var starts = c.Features.Select(FeatureId).Distinct().Select(f => new StartSpec(StartKind.Feature, f, null, null)).ToList();
            var newItems = new List<DevItem>();
            foreach (var it in c.Items)
            {
                var ni = NewItem(it, id, newItems.Count + 1);
                newItems.Add(ni);
                created.Add(new("アイテム", it.Key, ni.Id, it.Summary));
            }
            // 完了で取り込むとき、完了判定を満たさない（アイテムが終わっていない）なら「強制して閉じた」印を付ける（点検が拾える）
            var closedRec = status == CrStatus.Done
                ? new Closed(ctx.User, ctx.At, newItems.All(i => i.Status is ItemStatus.Verified or ItemStatus.OutOfScope) ? null : true, "取り込み時に完了として記録")
                : null;
            plan.Put(new ChangeRequest
            {
                Id = id, Title = c.Title.Trim(), Background = Clean(c.Background), Status = status, Closed = closedRec, ImportKey = c.Key, Notes = Clean(c.Notes),
                Starts = starts, Questions = c.Questions.Select(QuestionId).Distinct().ToList(), ExternalRefs = c.Refs, Items = newItems,
                Created = ctx.Stamp, History = [Hist("status", Jp.Name(status))],
            });
            created.Add(new("変更要求", c.Key, id, c.Title));
        }

        // 採番の記録（使った接頭辞だけ進める）。同じ操作の中で書く
        if (nextF > startF || nextC > startC || nextQ > startQ)
        {
            var tmp = snap.Clone();
            if (nextF > startF) tmp.Seq = IdAllocator.Advance(tmp, 'F', yymm, nextF - 1);
            if (nextC > startC) tmp.Seq = IdAllocator.Advance(tmp, 'C', yymm, nextC - 1);
            if (nextQ > startQ) tmp.Seq = IdAllocator.Advance(tmp, 'Q', yymm, nextQ - 1);
            plan.Put(tmp.Seq!);
        }
        return new ImportResult(plan, created, skipped);
    }

    static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
