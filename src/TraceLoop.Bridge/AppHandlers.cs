using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;
using TraceLoop.Core.Verify;

namespace TraceLoop.Bridge;

/// <summary>
/// 画面が呼ぶ要求の実装（Core の操作を呼ぶだけ。画面の画面専用のロジックは持たない）。読み取りは Query（並行に走ってよい）、
/// 台帳を書くものは Command（C# 側で 1 本ずつ・1 操作 = 1 トランザクション。コミット点を過ぎたら中断できない）。
/// CLI（trace features / trace qa）と同じ Core の関数を通るので、画面と CLI で結果が食い違わない。
/// </summary>
public static class AppHandlers
{
    /// <param name="ledgerDir">台帳のフォルダ。</param>
    /// <param name="log">ログ（Core の操作が <c>ledger.op</c> を書く）。</param>
    public static void Register(Bridge b, string ledgerDir, TimeProvider? clock = null, TraceLog? log = null, string? user = null)
    {
        LedgerSession Session() => new(ledgerDir, clock, userName: user is null ? null : () => user, log: log);

        // 機能どうしのデータでのつながり（地図 1 枚分の導出）は重いので、解析の日時と機能の記録が変わらない間は使い回す
        (string Key, IReadOnlyDictionary<string, IReadOnlySet<string>>? Value)? neighborsCache = null;
        var neighborsLock = new object();
        IReadOnlyDictionary<string, IReadOnlySet<string>>? CachedNeighbors(LedgerSnapshot snap)
        {
            string key;
            try
            {
                var at = snap.Config is { } cfg ? string.Join("|", cfg.Roots.Select(r => new LedgerIndex(ledgerDir).GetAnalysisState(r.Name)?.At)) : "";
                key = at + "#" + string.Join("|", snap.FileHash.Where(kv => kv.Key.StartsWith("features/", StringComparison.Ordinal)).OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => kv.Value));
            }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { return null; }
            lock (neighborsLock)
            {
                if (neighborsCache is { } c && c.Key == key) return c.Value;
                var v = FeatureNeighbors(snap, ledgerDir, clock);
                neighborsCache = (key, v);
                return v;
            }
        }

        // ---- 台帳の概要 ----
        b.Register<Empty, AppInfoResult>("app.info", Kind.Query, (_, _) => Run(() =>
        {
            var snap = LedgerStore.Load(ledgerDir);
            if (snap.Config is not { } cfg) throw new BridgeException(Codes.LedgerInvalid, "ledger.yml を読めません（trace check で原因を確認してください）");
            var index = new LedgerIndex(ledgerDir);
            return new AppInfoResult
            {
                Ledger = ledgerDir, System = cfg.System, Schema = (int)cfg.Schema, Version = typeof(AppHandlers).Assembly.GetName().Version?.ToString(3) ?? "0",
                Roots = [.. cfg.Roots.Select(r => new RootInfo { Name = r.Name, Analysis = index.GetAnalysisState(r.Name) is { } st ? new AnalysisInfo { Level = st.LevelLabel, Symbols = st.Symbols, At = st.At } : null })],
                Counts = new CountsInfo
                {
                    Features = snap.Features.Count, Tests = snap.TestItems.Count, Changes = snap.ChangeRequests.Count, Discussions = snap.Discussions.Count,
                    OpenDiscussions = snap.Discussions.Values.Count(q => q.Status is QStatus.Unanswered or QStatus.Proposed),
                },
            };
        }));

        // ---- 機能候補の確定（順 3b） ----
        b.Register<CandidatesRequest, CandidatesResult>("features.candidates", Kind.Query, (_, p) => Run(() =>
        {
            var (snap, root, graph, level) = LoadAnalysis(ledgerDir, p.Root);
            var accepted = FeatureOps.AcceptedKeys(snap);
            var cands = FeatureCandidates.Propose(graph);
            var min = p.Min ?? 0;
            var covered = FeatureOps.CoveredCandidates(snap, graph, cands);
            return new CandidatesResult
            {
                Root = root, Total = cands.Count, Accepted = cands.Count(c => accepted.ContainsKey(c.Key)), Level = level,
                Items = [.. cands.Where(c => c.Members.Count >= min).Select(c => new CandidateInfo
                {
                    Key = c.Key, Name = c.SuggestedName, Type = c.Type, Split = c.Split, Functions = c.Members.Count, Files = [.. c.Files],
                    Entries = [.. c.Entries.Select(e => new EntryInfo { Name = ImpactEngine.ShortName(e.Symbol.Symbol), Kind = Jp.Name(e.Kind) })],
                    Members = [.. c.Members.Take(40).Select(m => ImpactEngine.ShortName(m.Symbol))],
                    AcceptedBy = accepted.TryGetValue(c.Key, out var fid) ? fid : null,
                    CoveredBy = covered.TryGetValue(c.Key, out var cv) ? cv.Feature : null,
                })],
            };
        }));

        b.Register<AcceptRequest, AcceptResult>("features.accept", Kind.Command, (ctx, p) => Run(() =>
        {
            if (p.Keys.Count == 0) throw new BridgeException(Codes.InvalidPayload, "確定する候補がありません", new { path = "$.keys" });
            var (_, root, graph, _) = LoadAnalysis(ledgerDir, p.Root);
            var cands = FeatureCandidates.Propose(graph).ToDictionary(c => c.Key);
            var drafts = new List<FeatureOps.Draft>();
            foreach (var k in p.Keys.Distinct())
            {
                if (!cands.TryGetValue(k, out var c)) throw new BridgeException(Codes.NotFound, "候補が見つかりません（解析をやり直した可能性があります。一覧を読み直してください）");
                drafts.Add(FeatureOps.DraftOf(c, root));
            }
            ctx.PassCommitPoint();
            var f = FeatureOps.Accept(Session(), p.Name, p.Summary, drafts);
            return new AcceptResult { Id = f.Id, Name = f.Name, Entries = f.Scope?.Entries.Count ?? 0 };
        }));

        b.Register<Empty, FeatureListResult>("features.list", Kind.Query, (_, _) => Run(() =>
            new FeatureListResult
            {
                Items = [.. LedgerStore.Load(ledgerDir).Features.Values.OrderBy(f => f.Id, StringComparer.Ordinal).Select(f => new FeatureInfo
                {
                    Id = f.Id, Name = f.Name, Status = Jp.Name(f.Status), Summary = f.Summary, Entries = f.Scope?.Entries.Count ?? 0, Include = f.Scope?.Include.Count ?? 0,
                    Exclude = f.Scope?.Exclude.Count ?? 0, FromAnalysis = f.Origin?.Kind == OriginKind.Reverse,
                })],
            }));

        b.Register<RenameRequest, AcceptResult>("features.rename", Kind.Command, (ctx, p) => Run(() =>
        {
            ctx.PassCommitPoint();
            var f = FeatureOps.Rename(Session(), p.Id, p.Name);
            return new AcceptResult { Id = f.Id, Name = f.Name, Entries = f.Scope?.Entries.Count ?? 0 };
        }));

        // ---- 協議（未決一覧。順 4b） ----
        b.Register<Empty, QaListResult>("qa.list", Kind.Query, (_, _) => Run(() =>
        {
            var snap = LedgerStore.Load(ledgerDir);
            var today = DateOnly.FromDateTime((clock ?? AmbientClock.Default).GetLocalNow().DateTime);
            var blocking = snap.ChangeRequests.Values.SelectMany(cr => cr.Items.SelectMany(i => i.WaitingFor.Select(q => (q, item: i.Id)))).ToLookup(x => x.q, x => x.item);
            var changes = snap.ChangeRequests.Values.SelectMany(cr => cr.Questions.Select(q => (q, cr: cr.Id))).ToLookup(x => x.q, x => x.cr);
            int? Elapsed(Discussion q) => q.Asked?.At is { Length: >= 10 } at && DateOnly.TryParse(at[..10], out var d) ? Math.Max(0, today.DayNumber - d.DayNumber) : null;
            return new QaListResult
            {
                Counts = snap.Discussions.Values.GroupBy(q => Jp.Name(q.Status)).ToDictionary(g => g.Key, g => g.Count()),
                Items = [.. snap.Discussions.Values.OrderBy(q => q.Id, StringComparer.Ordinal).Select(q => new QaItem
                {
                    Id = q.Id, Title = q.Title, Status = Jp.Name(q.Status), Question = q.Question, Answer = q.Answer,
                    AskedBy = q.Asked?.By, AskedAt = q.Asked?.At, AnsweredBy = q.Answered?.By, AnsweredAt = q.Answered?.At, ElapsedDays = Elapsed(q), Parent = q.Parent,
                    Alternatives = [.. q.Alternatives.Select(a => new AltInfo
                    {
                        Id = a.Id, Letter = a.Id[(a.Id.LastIndexOf('-') + 1)..], Summary = a.Summary, Pros = a.Pros, Cons = a.Cons, Outcome = a.Outcome is { } o ? Jp.Name(o) : "未決", RejectedReason = a.RejectedReason,
                    })],
                    Decision = q.Decision is { } d ? new DecisionInfo { Alternative = d.Alternative, By = d.By, At = d.At } : null,
                    Refs = [.. q.Refs.Select(r => r.To)], Changes = [.. changes[q.Id]], BlockingItems = [.. blocking[q.Id]],
                    ReflectedBy = q.Decision is { } rdc ? QaOps.DependentsOf(snap, rdc.Alternative) : [], Related = [.. q.Related.Select(r => new RelatedInfo { To = r.To, Kind = Jp.Name(r.Kind), By = r.By, At = r.At, Note = r.Note })], NeedsReview = q.NeedsReview?.Reason, SourceFile = q.Source?.File, SourceSheet = q.Source?.Sheet,
                    DeferredUntil = q.Deferred?.Until, DeferredReason = q.Deferred?.Reason, WithdrawnReason = q.WithdrawnReason, StatusNote = StatusNote(q),
                })],
            };
        }));

        b.Register<DecideRequest, DecideResult>("qa.decide", Kind.Command, (ctx, p) => Run(() =>
        {
            var before = LedgerStore.Load(ledgerDir);
            var oldAlt = before.Discussions.TryGetValue(p.Id, out var bq) && bq.Status == QStatus.Decided ? bq.Decision?.Alternative : null;
            ctx.PassCommitPoint();
            var q = QaOps.Decide(Session(), p.Id, p.Alt, p.By, p.At, p.Note);
            return new DecideResult { Id = q.Id, Alternative = q.Decision!.Alternative, Repointed = oldAlt is not null && oldAlt != q.Decision.Alternative ? QaOps.DependentsOf(before, oldAlt) : [] };
        }));
        b.Register<QaAnswerRequest, QaStatusResult>("qa.answer", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return Status(QaOps.Answer(Session(), p.Id, p.Answer, p.By, p.At)); }));
        b.Register<QaProceedRequest, QaStatusResult>("qa.proceed", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return Status(QaOps.Proceed(Session(), p.Id, p.Reason)); }));
        b.Register<QaDeferRequest, QaStatusResult>("qa.defer", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return Status(QaOps.Defer(Session(), p.Id, p.Reason, p.Until)); }));
        b.Register<QaWithdrawRequest, QaStatusResult>("qa.withdraw", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return Status(QaOps.Withdraw(Session(), p.Id, p.Reason)); }));
        b.Register<QaReopenRequest, QaStatusResult>("qa.reopen", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return Status(QaOps.Reopen(Session(), p.Id, p.Reason)); }));
        b.Register<RippleRequest, RippleResult>("ripple.get", Kind.Query, (_, p) => Run(() =>
        {
            var snap = LedgerStore.Load(ledgerDir);
            var neighbors = CachedNeighbors(snap);
            var (pairs, items) = LedgerRipple.For(snap, p.Id, neighbors);
            var q = snap.Discussions.GetValueOrDefault(p.Id);
            return new RippleResult
            {
                Id = p.Id, Direction = q is { Status: QStatus.Unanswered or QStatus.Proposed } ? "open" : "concluded", Analysed = neighbors is not null,
                Pairs = [.. pairs.Select(x => new RipplePairInfo { Subject = x.Subject, Source = x.Source, Via = x.Via, Feature = x.Feature, ViaFeature = x.ViaFeature, SourceStatus = x.SourceStatus, SourceOn = x.SourceOn })],
                Items = [.. items.Select(x => new RippleItemInfo { Item = x.Item, Cr = x.Cr, Via = x.Via, Feature = x.Feature, ViaFeature = x.ViaFeature, Status = x.Status })],
            };
        }));
        b.Register<QaRelateRequest, QaStatusResult>("qa.relate", Kind.Command, (ctx, p) => Run(() =>
        {
            if (!Jp.TryParse<RelatedKind>(p.Kind, out var kind)) throw new BridgeException(Codes.BadRequest, $"関連の種類が正しくありません: {p.Kind}");
            ctx.PassCommitPoint();
            return Status(kind is RelatedKind.ResolvedBy or RelatedKind.Duplicate ? QaOps.ResolveBy(Session(), p.Id, p.To, kind, p.Note) : QaOps.Relate(Session(), p.Id, p.To, kind, p.Note));
        }));
        b.Register<QaReflectRequest, QaReflectResult>("qa.reflect", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); var it = QaOps.Reflect(Session(), p.Id, p.Cr, p.Summary); return new QaReflectResult { Item = it.Id, Cr = Ids.ParentOfItem(it.Id) }; }));
        b.Register<QaAddRequest, QaAddResult>("qa.add", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); return new QaAddResult { Id = QaOps.Add(Session(), p.Title, p.Question, p.Parent, p.Refs).Id }; }));
        b.Register<QaAltAddRequest, QaAltAddResult>("qa.alt_add", Kind.Command, (ctx, p) => Run(() =>
        {
            ctx.PassCommitPoint();
            var a = QaOps.AddAlternative(Session(), p.Id, p.Summary, p.Pros, p.Cons);
            return new QaAltAddResult { Id = p.Id, Alt = a.Id, Letter = a.Id[(a.Id.LastIndexOf('-') + 1)..] };
        }));
        b.Register<QaReleaseRequest, QaReleaseResult>("qa.release", Kind.Command, (ctx, p) => Run(() =>
        {
            // 画面からは範囲の指定が必須（CLI の「省略時は全部」を、空の要求や画面の不具合で踏まない）
            if (string.IsNullOrWhiteSpace(p.Q) && string.IsNullOrWhiteSpace(p.Item)) throw new BridgeException(Codes.InvalidPayload, "解除する協議かアイテムを指定してください", new { path = "$.q" });
            ctx.PassCommitPoint();
            return new QaReleaseResult { Released = [.. QaOps.Release(Session(), p.Item, p.Q)] };
        }));
        b.Register<QaLinkRequest, DoneResult>("qa.link", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); QaOps.Link(Session(), p.Cr, p.Q); return new DoneResult { Done = true }; }));
        b.Register<QaWaitRequest, DoneResult>("qa.wait", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); QaOps.Wait(Session(), p.Item, p.Q); return new DoneResult { Done = true }; }));

        // ---- システムマップ（順 5）: 地図 1 枚分を導出して返す ----
        b.Register<MapRequest, MapResult>("map.model", Kind.Query, (_, p) => Run(() => MapBuilder.Build(ledgerDir, p.Root, clock)));

        // ---- 台帳の点検（概要の「点検」。ソースの解析はやり直さず、索引にある解析結果で照合する） ----
        b.Register<Empty, SweepResult>("sweep.run", Kind.Query, (_, _) => Run(() =>
        {
            var snap = LedgerStore.Load(ledgerDir);
            if (snap.Config is not { } cfg) throw new BridgeException(Codes.LedgerInvalid, "ledger.yml を読めません（trace check で原因を確認してください）");
            IReadOnlyDictionary<string, AnalysisView> analysis = new Dictionary<string, AnalysisView>();
            try { analysis = SweepAnalysis.Load(new LedgerIndex(ledgerDir), cfg, snap.Local); } catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { }
            var found = LedgerSweep.Run(snap, DateOnly.FromDateTime((clock ?? AmbientClock.Default).GetLocalNow().DateTime), LedgerSweep.DefaultLongDays, analysis);
            var label = LedgerSweep.Kinds.ToDictionary(k => k.Code, k => k.Label);
            var order = LedgerSweep.Kinds.Select((k, i) => (k.Code, i)).ToDictionary(x => x.Code, x => x.i);
            return new SweepResult
            {
                Analysed = analysis.Count > 0, Warnings = found.Count(f => f.Severity == Severity.Warning), Infos = found.Count(f => f.Severity == Severity.Info),
                Findings = [.. found.OrderBy(f => f.Severity).ThenBy(f => order[f.Code]).Select(f => new SweepFindingInfo
                {
                    Code = f.Code, Label = label[f.Code], Severity = f.Severity == Severity.Warning ? "警告" : "情報", Subject = f.Subject, Related = f.Related, Message = f.Message, Suggest = f.Suggest,
                })],
            };
        }));

        // ---- 変更要求の一覧（紐づけの選択肢） ----
        b.Register<Empty, CrListResult>("cr.list", Kind.Query, (_, _) => Run(() =>
        {
            var snap = LedgerStore.Load(ledgerDir);
            return new CrListResult
            {
                Items = [.. snap.ChangeRequests.Values.OrderBy(c => c.Id, StringComparer.Ordinal).Select(c => new CrInfo
                {
                    Id = c.Id, Title = c.Title, Status = Jp.Name(c.Status),
                    Blockers = c.Status is CrStatus.Done or CrStatus.Cancelled ? [] : [.. CrOps.Evaluate(snap, c).Blockers],
                    ClosedAt = c.Closed?.At, ClosedForced = c.Closed?.Forced == true, ClosedNote = c.Closed?.Reason,
                    Items = [.. c.Items.Select(i => new CrItemInfo { Id = i.Id, Summary = i.Summary, Status = Jp.Name(i.Status), Kind = Jp.Name(i.Kind), Method = i.Verified is { } vv ? Jp.Name(vv.Method) : null })],
                })],
            };
        }));

        // ---- 変更要求の画面の操作（0.77A）----
        b.Register<ItemApplyRequest, ItemApplyResult>("item.apply", Kind.Command, (ctx, p) => Run(() =>
        {
            if (p.Ids.Count == 0) throw new BridgeException(Codes.BadRequest, "アイテムを選んでください");
            ctx.PassCommitPoint();
            IReadOnlyList<DevItem> done;
            if (p.Action == "verify")
            {
                if (p.Method is null || !Jp.TryParse<VerifyMethod>(p.Method, out var m)) throw new BridgeException(Codes.BadRequest, $"確認方法は {string.Join(" / ", Jp.Names<VerifyMethod>())} のどれかです");
                done = ItemBulk.VerifyMany(Session(), p.Ids, m, p.Note);
            }
            else if (p.Action == "status")
            {
                if (p.To is null || !Jp.TryParse<ItemStatus>(p.To, out var st)) throw new BridgeException(Codes.BadRequest, $"状態は {string.Join(" / ", Jp.Names<ItemStatus>())} のどれかです");
                done = ItemBulk.SetStatusMany(Session(), p.Ids, st, p.Reason);
            }
            else throw new BridgeException(Codes.BadRequest, $"操作は status か verify です: {p.Action}");
            return new ItemApplyResult { Count = done.Count, Ids = [.. done.Select(i => i.Id)] };
        }));
        b.Register<CrCloseRequest, CrCloseResult>("cr.close", Kind.Command, (ctx, p) => Run(() =>
        {
            // trace cr close と同じ CrOps.Close。画面の 3 つの道（そのまま・持ち越し・強制）を 1 つの要求に
            var (force, carry) = p.Mode switch
            {
                "close" => (false, (string?)null),
                "carry" => (false, string.IsNullOrWhiteSpace(p.CarryTo) ? throw new BridgeException(Codes.BadRequest, "持ち越し先（変更要求の ID か新しい題名）を入れてください") : p.CarryTo.Trim()),
                "force" => (true, null),
                _ => throw new BridgeException(Codes.BadRequest, $"閉じ方は close・carry・force のどれかです: {p.Mode}"),
            };
            ctx.PassCommitPoint();
            var cr = CrOps.Close(Session(), p.Id, force, p.Reason, carry);
            return new CrCloseResult { Status = Jp.Name(cr.Status), Forced = cr.Closed?.Forced == true, Note = cr.Closed?.Reason };
        }));
        b.Register<CrCancelRequest, DoneResult>("cr.cancel", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); CrOps.Cancel(Session(), p.Id, p.Reason); return new DoneResult { Done = true }; }));
        b.Register<CrReopenRequest, DoneResult>("cr.reopen", Kind.Command, (ctx, p) => Run(() => { ctx.PassCommitPoint(); CrOps.Reopen(Session(), p.Id, p.Reason); return new DoneResult { Done = true }; }));

        // ---- 振り分け（変更要求の「振り分け」タブ、0.80A）----
        b.Register<ScreenListRequest, ScreenListResult>("screen.list", Kind.Query, (_, p) => Run(() => ScreenList(ledgerDir, p.Cr)));
        b.Register<ScreenDecideRequest, ScreenDecideResult>("screen.decide", Kind.Command, (ctx, p) => Run(() =>
        {
            // trace screen --rank … --decision … と同じ ImpactOps.Screen（1 回 = 1 トランザクション。1 件でも断れば全体が戻る）
            if (!Jp.TryParse<Decision>(p.Decision, out var decision)) throw new BridgeException(Codes.BadRequest, $"決定は {string.Join(" / ", Jp.Names<Decision>())} のどれかです: {p.Decision}");
            var kind = ItemKind.Change;
            if (p.Kind is not null && !Jp.TryParse(p.Kind, out kind)) throw new BridgeException(Codes.BadRequest, $"種類は {string.Join(" / ", Jp.Names<ItemKind>())} のどれかです: {p.Kind}");
            if (p.Ranks.Count == 0) throw new BridgeException(Codes.BadRequest, "候補を選んでください");
            if (decision == Decision.Excluded && string.IsNullOrWhiteSpace(p.Reason)) throw new BridgeException(Codes.BadRequest, "対象外には理由を 1 行残してください");
            var pick = PickCandidates(ledgerDir, p.Cr, p.Run, p.Ranks);
            var reqs = pick.Select(x => new ImpactOps.ScreenRequest(new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash },
                x.Dist < 0 ? null : x.Dist, x.Why, decision, p.Reason, p.Summary, kind)).ToList();
            ctx.PassCommitPoint();
            var outcomes = ImpactOps.Screen(Session(), p.Cr, p.Run, reqs);
            return new ScreenDecideResult { Outcomes = [.. outcomes.Select((o, i) => new ScreenOutcomeInfo { Rank = pick[i].Rank, Decision = Jp.Name(o.Decision), Item = o.ItemId, Replaced = o.Replaced })] };
        }));
        b.Register<ImpactRunRequest, ImpactRunResult>("impact.run", Kind.Command, (ctx, p) => Run(() =>
        {
            ctx.PassCommitPoint();
            try
            {
                var starts = p.Starts?.Select(ToStart).ToList();
                var r = ImpactRunner.RunForCr(ledgerDir, p.Cr, Session(), clock, log, starts: starts);
                return new ImpactRunResult { Run = r.Run, Total = r.Total, Budget = r.Budget, Stored = r.Stored, Level = r.Level, Cochange = r.CochangeNote };
            }
            catch (ImpactRunException e) { throw new BridgeException(e.Code == ImpactRunException.NotFound ? Codes.NotFound : Codes.BadRequest, e.Message); }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { throw new BridgeException(Codes.Internal, $"候補を保存できませんでした（{e.GetType().Name}）。もう一度洗い出してください"); }
        }));

        b.Register<ScreenUndoRequest, ScreenUndoResult>("screen.undo", Kind.Command, (ctx, p) => Run(() =>
        {
            // 0.81A: 決定を取り消して未決に戻す（trace screen --undo と同じ ImpactOps.Unscreen。附番済み・未決を含めば全体を断る）
            if (p.Ranks.Count == 0) throw new BridgeException(Codes.BadRequest, "候補を選んでください");
            var pick = PickCandidates(ledgerDir, p.Cr, p.Run, p.Ranks);
            ctx.PassCommitPoint();
            var n = ImpactOps.Unscreen(Session(), p.Cr, p.Run, [.. pick.Select(x => new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash })]);
            return new ScreenUndoResult { Count = n };
        }));
        b.Register<ImpactHitsRequest, ImpactHitsResult>("impact.hits", Kind.Query, (_, p) => Run(() =>
        {
            // 0.81A: 組み立て中の起点の合い具合（語ごとの関数の数・機能の範囲の関数の数）。解析が無ければ NOT_FOUND（scan の案内）
            var (snap, _, g, _) = LoadAnalysis(ledgerDir, null);
            return new ImpactHitsResult
            {
                Words = [.. p.Words.Select(w => w.Trim()).Where(w => w.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Select(w => WordHit(StartAdvisor.Hits(g, w), g))],
                Features = [.. p.Features.Distinct(StringComparer.Ordinal).Select(f => snap.Features.TryGetValue(f, out var feat)
                    ? new FeatureHitInfo { Id = f, Name = feat.Name, Functions = FeatureCandidates.Resolve(feat, g).Count }
                    : throw new BridgeException(Codes.NotFound, $"機能が台帳にありません: {f}"))],
                TooBroadAt = StartAdvisor.TooBroad, WarnAt = StartAdvisor.WarnAt, RecommendedMax = StartAdvisor.RecommendedMax,
            };
        }));
        b.Register<ImpactSuggestRequest, ImpactSuggestResult>("impact.suggest", Kind.Query, (_, p) => Run(() =>
        {
            var (_, _, g, _) = LoadAnalysis(ledgerDir, null);
            var (proposed, cands, nomatch, broad) = StartAdvisor.Propose(g, p.Text);
            return new ImpactSuggestResult { Words = [.. proposed.Select(h => WordHit(h))], Candidates = cands, NoMatch = nomatch, TooBroad = broad };
        }));

        // ---- 動作確認（変更要求の「動作確認」タブ、FN-14 の段 3）----
        b.Register<VerifyCrRequest, VerifyCrResult>("verify.check", Kind.Query, (_, p) => Run(() => VerifyFor(ledgerDir, p.Cr, log).Result));
        b.Register<VerifyCrRequest, VerifyApplyResult>("verify.apply", Kind.Command, (ctx, p) => Run(() =>
        {
            // 足りない確認を開発アイテムに（trace verify check --cr --apply と同じ。同じ要約のアイテムは足さない）
            var (r, a, cr) = VerifyFor(ledgerDir, p.Cr, log);
            if (r.Problem is not null || a is null) throw new BridgeException(Codes.BadRequest, r.Problem == "not_configured" ? "動作確認の照合が設定されていません（local.yml の verify.statescope）" : "「対象」に振り分けた関数がありません");
            var proposals = VerifyCr.ItemsFor(a, cr.Items);
            ctx.PassCommitPoint();
            var session = Session();
            return new VerifyApplyResult { Added = [.. proposals.Select(x => ItemOps.Add(session, cr.Id, x.Summary, x.Kind)).Select(i => new VerifyAddedInfo { Id = i.Id, Kind = Jp.Name(i.Kind), Summary = i.Summary })] };
        }));
    }

    /// <summary>
    /// 0.71A（FN-14 の段 3）: 変更要求の照合。trace verify check --cr と同じ入力（local.yml の verify.statescope）と同じ計算。
    /// 索引が設定されていない・「対象」の関数が無いときはエラーにせず Problem で返す（画面は案内を出す）。ほかの揃わない理由は E_NOT_FOUND / E_BAD_REQUEST。
    /// </summary>
    static (VerifyCrResult Result, VerifyAssessment? Assessment, ChangeRequest Cr) VerifyFor(string ledgerDir, string crId, TraceLog? log)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var snap = LedgerStore.Load(ledgerDir);
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new BridgeException(Codes.NotFound, $"変更要求が台帳にありません: {crId}");
        VerifyCrResult Empty(string problem, bool runsConfigured = false) => new()
        {
            Cr = cr.Id, Problem = problem, RunsConfigured = runsConfigured, Units = [], AffectedUnits = 0, AffectedPoints = 0, DirectPoints = 0,
            Plan = [], ManualOnly = [], RunsButNotObserve = [], Excess = 0, Fallback = [], Findings = [], Proposals = [],
        };
        VerifyInputs inp;
        try { inp = VerifyLoader.FromLedger(ledgerDir, snap); }
        catch (VerifySetupException e) when (e.Problem == VerifySetupProblem.NotConfigured) { return (Empty("not_configured"), null, cr); }
        catch (VerifySetupException e) { throw new BridgeException(e.Problem is VerifySetupProblem.IndexInvalid ? Codes.BadRequest : Codes.NotFound, e.Message); }
        var ch = VerifyCr.ChangeFrom(cr, inp.Root);
        if (ch.Units.Count == 0) return (Empty("no_targets", inp.RunsConfigured), null, cr);
        var a = VerifyEngine.Assess(inp.Model, ch, inp.Runs);
        var s = inp.Model.Stats;
        log?.Write(new VerifyCheckEvent(LogRootName.From(inp.Root), s.Points, s.PointsLinked, inp.Model.Scenarios.Count, 1, a.Advised.Count, a.Findings.Count, sw.ElapsedMilliseconds, LogOutcome.Ok));
        return (new VerifyCrResult
        {
            Cr = cr.Id, Root = inp.Root, RunsConfigured = inp.RunsConfigured, At = ch.At,
            Stats = new VerifyStatsInfo { Units = s.Units, Elements = s.Elements, ElementsLinked = s.ElementsLinked, Points = s.Points, PointsLinked = s.PointsLinked, Scenarios = inp.Model.Scenarios.Count, Runs = inp.Runs.Count },
            Units = VerifyLoader.UnitNames(a.Units), AffectedUnits = a.AffectedUnits, AffectedPoints = a.AffectedPoints.Count, DirectPoints = a.DirectPoints.Count,
            Plan = [.. a.Plan], ManualOnly = [.. a.ManualOnly ?? []], RunsButNotObserve = [.. a.RunsButNotObserve], Excess = a.Excess.Count, Fallback = [.. a.Fallback ?? []],
            Findings = [.. a.Findings.Select(f => new VerifyFindingInfo { Kind = f.Kind, Point = f.Point, Scenario = f.Scenario, Detail = f.Detail })],
            Proposals = [.. VerifyCr.ItemsFor(a, cr.Items).Select(p => new VerifyProposalInfo { Kind = Jp.Name(p.Kind), Summary = p.Summary, Reason = p.Reason })],
            Command = VerifyLoader.RunCommand(a.Advised),
        }, a, cr);
    }

    /// <summary>
    /// 0.80A: 振り分けの一覧（trace screen &lt;CR&gt; と同じ入力: 最新の実行・索引の候補・YAML の決定）。洗い出しが無い・候補が消えたときはエラーにせず Problem で返す
    /// （画面は案内とやり直しのボタンを出す）。前の実行の決定は、同じ関数の最後の決定を印として返す（新しい実行では未決のまま）。
    /// </summary>
    static ScreenListResult ScreenList(string ledgerDir, string crId)
    {
        var snap = LedgerStore.Load(ledgerDir);
        if (!snap.ChangeRequests.TryGetValue(crId, out var cr)) throw new BridgeException(Codes.NotFound, $"変更要求が台帳にありません: {crId}");
        var closed = cr.Status is CrStatus.Done or CrStatus.Cancelled;
        var canRun = !closed && cr.Starts.Count > 0;
        var hint = !closed && cr.Starts.Count == 0 ? $"trace impact --cr {cr.Id} -k <語>" : null;
        ScreenListResult Head(long? run, string? problem, string? level, int budget) => new()
        {
            Cr = cr.Id, Status = Jp.Name(cr.Status), Closed = closed, CanRun = canRun, Hint = hint, Run = run, Runs = cr.AnalysisRuns.Count, Problem = problem, Level = level,
            Budget = budget, Decided = 0, Candidates = [], Starts = StartsOf(snap, cr),
        };
        if (cr.AnalysisRuns.Count == 0) return Head(null, "no_runs", null, 0);
        var last = cr.AnalysisRuns.MaxBy(r => r.Run)!;
        var cands = new LedgerIndex(ledgerDir).LoadCandidates(cr.Id, last.Run);
        var head = Head(last.Run, null, Jp.Name(last.Input.Level), (int)last.Result.Shown);
        if (cands.Count == 0) return head with { Problem = "expired" };
        static string? Sym(Screening s) => s.Target.Anchor?.Symbol;
        var now = cr.Screening.Where(s => s.Run == last.Run && Sym(s) is not null).GroupBy(s => Sym(s)!).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var before = cr.Screening.Where(s => s.Run < last.Run && Sym(s) is not null).GroupBy(s => Sym(s)!)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Run).Last(), StringComparer.Ordinal);
        return head with
        {
            Decided = cands.Count(x => x.InBudget && now.ContainsKey(x.Symbol)),
            Candidates = [.. cands.Select(x =>
            {
                now.TryGetValue(x.Symbol, out var d);
                before.TryGetValue(x.Symbol, out var pv);
                return new ScreenCandidateInfo
                {
                    Rank = x.Rank, Name = ImpactEngine.ShortName(x.Symbol), File = x.File, Score = x.Score, Dist = x.Dist, InBudget = x.InBudget, Why = x.Why,
                    Decision = d is null ? null : Jp.Name(d.Decision), Item = d?.Item, Reason = d?.Reason,
                    Prev = pv is null ? null : Jp.Name(pv.Decision), PrevItem = pv?.Item, PrevRun = pv?.Run,
                };
            })],
        };
    }

    /// <summary>
    /// 振り分けの決定・取り消しの対象の候補（順位 → 索引の候補）。画面は最新の実行だけを扱う: 見ている間に別の所（CLI・別の窓）で洗い出し直されたら、
    /// 古い実行に書かずに断る（読み直してもらう。0.80A のレビューで足した守り）。候補が索引に無い・保存されていない順位は NOT_FOUND。
    /// </summary>
    static List<CandidateRow> PickCandidates(string ledgerDir, string cr, long run, IReadOnlyList<int> ranks)
    {
        if (LedgerStore.Load(ledgerDir).ChangeRequests.TryGetValue(cr, out var crNow) && crNow.AnalysisRuns.Count > 0 && crNow.AnalysisRuns.Max(r => r.Run) is var latest && latest != run)
            throw new BridgeException(Codes.BadRequest, $"{cr} には新しい洗い出し（実行 {latest}）があります。振り分けを読み直してください");
        var cands = new LedgerIndex(ledgerDir).LoadCandidates(cr, run);
        if (cands.Count == 0) throw new BridgeException(Codes.NotFound, $"{cr} の実行 {run} の候補が索引にありません。洗い出しをやり直してください");
        var pick = new List<CandidateRow>();
        foreach (var r in ranks.Distinct())
            pick.Add(cands.FirstOrDefault(x => x.Rank == r) ?? throw new BridgeException(Codes.NotFound, $"順位 {r} の候補は保存されていません"));
        return pick;
    }

    static WordHitInfo WordHit(StartAdvisor.WordHit h, AnalysisGraph? g = null) => new()
    {
        Word = h.Word, Total = h.Total, Name = h.NameHits, Body = h.BodyHits, Samples = [.. h.Samples], TooBroad = h.Total > StartAdvisor.TooBroad,
        Narrower = g is null ? [] : [.. StartAdvisor.Narrower(g, h).Select(x => new NarrowerWord { Word = x.Word, Total = x.Total })],
    };

    /// <summary>画面の起点（種類は日本語の名前）を Core の起点に。関数は記号だけ（位置は記録済みの起点から Core が引く）。</summary>
    static StartSpec ToStart(StartInfo s) =>
        !Jp.TryParse<StartKind>(s.Kind, out var k) ? throw new BridgeException(Codes.BadRequest, $"起点の種類は {string.Join(" / ", Jp.Names<StartKind>())} のどれかです: {s.Kind}")
        : k switch
        {
            StartKind.Keyword => new StartSpec(k, null, s.Value, null),
            StartKind.Feature => new StartSpec(k, s.Value, null, null),
            _ => new StartSpec(k, null, null, new Anchor { Root = "", File = "", Kind = AnchorKind.Function, Symbol = s.Value }),
        };

    /// <summary>記録した起点を画面の形に（機能は名前、関数は短い名前を表示名に）。</summary>
    static List<StartInfo> StartsOf(LedgerSnapshot snap, ChangeRequest cr) =>
        [.. cr.Starts.Select(s => s.Kind switch
        {
            StartKind.Feature => new StartInfo { Kind = Jp.Name(s.Kind), Value = s.Feature ?? "", Label = s.Feature is { } f && snap.Features.TryGetValue(f, out var feat) ? $"{feat.Name}（{f}）" : s.Feature ?? "" },
            StartKind.Keyword => new StartInfo { Kind = Jp.Name(s.Kind), Value = s.Keyword ?? "", Label = s.Keyword ?? "" },
            _ => new StartInfo { Kind = Jp.Name(s.Kind), Value = s.Anchor?.Symbol ?? "", Label = s.Anchor?.Symbol is { } sym ? ImpactEngine.ShortName(sym) : s.Anchor?.File ?? "" },
        })];

    /// <summary>機能どうしの、データでのつながり（解析があるとき）。同じデータを読み書きする機能は隣どうし。解析が無ければ null（同じ機能だけで出す）。</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>>? FeatureNeighbors(LedgerSnapshot snap, string ledgerDir, TimeProvider? clock = null)
    {
        try
        {
            var map = MapBuilder.Build(ledgerDir, null, clock);
            if (!map.HasAnalysis) return null;
            var byData = map.Edges.GroupBy(e => e.Data).ToDictionary(g => g.Key, g => g.Select(e => e.Feature).Distinct().ToList());
            var res = new Dictionary<string, HashSet<string>>();
            foreach (var fs in byData.Values)
                foreach (var f in fs) { if (!res.TryGetValue(f, out var set)) res[f] = set = []; foreach (var g in fs.Where(g => g != f)) set.Add(g); }
            return res.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<string>)kv.Value);
        }
        catch (Exception e) when (e is BridgeException or Microsoft.Data.Sqlite.SqliteException or IOException) { return null; }
    }

    static QaStatusResult Status(Discussion d) => new() { Id = d.Id, Status = Jp.Name(d.Status) };

    /// <summary>直近の状態変更の理由（追加回答なしで進める・保留・取り下げの理由。台帳の履歴から）。</summary>
    static string? StatusNote(Discussion q) =>
        q.History.LastOrDefault(h => h.Field == "status" && h.To == Jp.Name(q.Status))?.Reason;

    /// <summary>解析結果（最初の root、または指定の root）と台帳を読む。</summary>
    static (LedgerSnapshot Snap, string Root, TraceLoop.Core.Index.AnalysisGraph Graph, string Level) LoadAnalysis(string dir, string? rootOpt)
    {
        var snap = LedgerStore.Load(dir);
        if (snap.Config is not { } cfg) throw new BridgeException(Codes.LedgerInvalid, "ledger.yml を読めません（trace check で原因を確認してください）");
        var index = new LedgerIndex(dir);
        var root = rootOpt is not null ? cfg.Roots.FirstOrDefault(r => r.Name == rootOpt) : cfg.Roots.FirstOrDefault(r => index.GetAnalysisState(r.Name) is not null) ?? cfg.Roots.FirstOrDefault();
        if (root is null) throw new BridgeException(Codes.NotFound, "root が見つかりません");
        if (index.GetAnalysisState(root.Name) is not { } st || index.LoadGraph(root.Name) is not { } g)
            throw new BridgeException(Codes.NotFound, $"root {root.Name} の解析結果がありません。先に trace scan --reverse を実行してください", new { root = root.Name });
        return (snap, root.Name, g, st.Level);
    }

    /// <summary>Core の例外を契約のエラーにする（台帳の内容は入れない。メッセージは Core が人に見せる前提の短文）。</summary>
    internal static Task<T> Run<T>(Func<T> f) => Task.Run(() =>
    {
        try { return f(); }
        catch (BridgeException) { throw; }
        catch (LedgerRequestException e) { throw new BridgeException(Codes.BadRequest, e.Message); }
        catch (LedgerException e) { throw new BridgeException(MapCode(e.Code), e.Message, e.Retryable ? new { retry = true } : null); }
    });

    static string MapCode(string code) => LogCode.Allowed.Contains(code) ? code : Codes.Internal;
}
