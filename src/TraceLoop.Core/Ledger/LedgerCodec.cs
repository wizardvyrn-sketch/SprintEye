using System.Text.RegularExpressions;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>
/// 台帳の YAML ↔ 記録（Models.cs）。読みはスキーマの規則どおりに厳密に（未知のキー・型・必須・条件付き必須・列挙値はエラー。spec 03 §3.6.2）、
/// 書きは正規の形（キーの順固定・空の項目を書かない・文字列はダブルクォート）。Read* はエラーが 1 つでもあれば null を返す。
/// </summary>
public static class LedgerCodec
{
    const string TsForm = "2026-11-05T16:30:00+09:00";
    static readonly Regex RootName = new(@"^[A-Za-z][A-Za-z0-9_-]*$", RegexOptions.Compiled);
    static readonly Regex PrefixKey = new(@"^[ABDEG-PR-SU-Z]$", RegexOptions.Compiled);
    static readonly Regex CounterPrefix = new(@"^[A-Z]$", RegexOptions.Compiled);
    static readonly Regex CounterYm = new(@"^\d{4}$", RegexOptions.Compiled);

    // =====================================================================================================  読み: 部品

    static Stamp? RdStamp(YReader? r)
    {
        if (r is null) return null;
        var by = r.Str("by", true);
        var at = r.Str("at", true, Ids.Timestamp, TsForm);
        r.Done();
        return by is null || at is null ? null : new Stamp(by, at);
    }

    static Anchor? RdAnchor(YReader? r)
    {
        if (r is null) return null;
        var root = r.Str("root", true);
        var file = r.Str("file", true);
        var kind = r.Enum<AnchorKind>("kind");
        var symbol = r.Str("symbol");
        var hash = r.Str("hash", pattern: Ids.Hash, form: "v1:77d2e0a9c351");
        var rev = r.Str("rev");
        var locator = r.Str("locator");
        r.Done();
        return root is null || file is null ? null : new Anchor { Root = root, File = file, Kind = kind, Symbol = symbol, Hash = hash, Rev = rev, Locator = locator };
    }

    static List<Anchor> RdAnchors(YReader r, string key) => [.. r.MapList(key).Select(RdAnchor).OfType<Anchor>()];

    static DocumentRef? RdDocRef(YReader? r)
    {
        if (r is null) return null;
        var root = r.Str("root", true);
        var file = r.Str("file", true);
        var section = r.Str("section");
        r.Done();
        return root is null || file is null ? null : new DocumentRef(root, file, section);
    }

    static List<HistoryEntry> RdHistory(YReader r)
    {
        var res = new List<HistoryEntry>();
        foreach (var h in r.MapList("history"))
        {
            var at = h.Str("at", true, Ids.Timestamp, TsForm);
            var by = h.Str("by", true);
            var field = h.Str("field", true);
            var from = h.Str("from", nullable: true, allowEmpty: true);
            if (!h.Has("to")) h.Fail("to", "必須の項目 'to' がありません（値がないときは null と書きます）");
            var to = h.Str("to", nullable: true, allowEmpty: true);
            var cause = h.Enum<HistoryCause>("cause", true);
            var rf = h.Str("ref");
            var reason = h.Str("reason");
            h.Done();
            if (at is null || by is null || field is null || cause is null) continue;
            res.Add(new HistoryEntry { At = at, By = by, Field = field, From = from, To = to, Cause = cause.Value, Ref = rf, Reason = reason });
        }
        return res;
    }

    readonly record struct Common(IReadOnlyList<string> FormerIds, Stamp? Created, Stamp? Updated, IReadOnlyList<HistoryEntry> History, string? Notes, string? ImportKey);

    static Common RdCommon(YReader r, Regex idPattern, string form, bool createdRequired = true)
    {
        var former = r.StrList("former_ids", idPattern, form);
        var notes = r.Str("notes", allowEmpty: true);
        var importKey = r.Str("import_key");
        var created = r.Has("created") || createdRequired ? RdStamp(r.Map("created", createdRequired)) : null;
        var updated = RdStamp(r.Map("updated"));
        var history = RdHistory(r);
        return new Common(former, created, updated, history, notes, importKey);
    }

    static Relation? RdRelation(YReader r)
    {
        var type = r.Enum<RelationType>("type", true);
        var to = r.Str("to", pattern: Ids.Any, form: "F2611_002");
        DataTarget? toData = null;
        if (r.Map("to_data") is { } td)
        {
            var kind = td.Enum<DataKind>("kind", true);
            var name = td.Str("name", true);
            td.Done();
            if (kind is not null && name is not null) toData = new DataTarget(kind.Value, name);
        }
        if ((to is null) == (toData is null) && r.Errors == 0) r.Fail("to", "つながりの相手は 'to'（ID）か 'to_data'（データ）のどちらか 1 つを書いてください");
        var cert = r.Enum<Certainty>("certainty", true);
        var basis = r.Str("basis");
        var decided = RdStamp(r.Map("decided"));
        r.Done();
        return type is null || cert is null ? null : new Relation { Type = type.Value, To = to, ToData = toData, Certainty = cert.Value, Basis = basis, Decided = decided };
    }

    // =====================================================================================================  読み: 機能 F・検査事項 T

    public static Feature? ReadFeature(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var id = r.Str("id", true, Ids.F, "F2611_001");
        var c = RdCommon(r, Ids.F, "F2611_001");
        var name = r.Str("name", true);
        var summary = r.Str("summary", allowEmpty: true);
        var status = r.Enum<RecordStatus>("status", true);
        var mergedInto = r.Str("merged_into", pattern: Ids.F, form: "F2611_001");
        var retired = r.Str("retired_reason");
        Origin? origin = null;
        if (r.Map("origin") is { } o)
        {
            var kind = o.Enum<OriginKind>("kind", true);
            var run = o.Str("run", pattern: Ids.Date, form: "2026-11-05");
            var note = o.Str("note", allowEmpty: true);
            o.Done();
            if (kind is not null) origin = new Origin(kind.Value, run, note);
        }
        Scope? scope = null;
        if (r.Map("scope") is { } s)
        {
            var entries = new List<ScopeEntry>();
            foreach (var e in s.MapList("entries"))
            {
                var anchor = RdAnchor(e.Map("anchor", true));
                var kind = e.Enum<EntryKind>("kind", true);
                var cert = e.Enum<Certainty>("certainty");
                e.Done();
                if (anchor is not null && kind is not null) entries.Add(new ScopeEntry(anchor, kind.Value, cert));
            }
            var include = RdAnchors(s, "include");
            var exclude = RdAnchors(s, "exclude");
            s.Done();
            scope = new Scope(entries, include, exclude);
        }
        DocInfo? doc = null;
        if (r.Map("doc") is { } dr)
        {
            var state = dr.Enum<DocState>("state", true);
            var refs = dr.MapList("refs").Select(RdDocRef).OfType<DocumentRef>().ToList();
            dr.Done();
            if (state is not null) doc = new DocInfo(state.Value, refs);
        }
        var relations = r.MapList("relations").Select(RdRelation).OfType<Relation>().ToList();
        if (status == RecordStatus.Merged && mergedInto is null && !r.Has("merged_into")) r.Fail("merged_into", "status が「統合済み」のときは merged_into（残した ID）が必要です");
        if (status == RecordStatus.Retired && retired is null && !r.Has("retired_reason")) r.Fail("retired_reason", "status が「廃止」のときは retired_reason（理由）が必要です");
        r.Done();
        if (r.Errors > 0 || id is null || name is null || status is null) return null;
        return new Feature
        {
            Id = id, FormerIds = c.FormerIds, Created = c.Created, Updated = c.Updated, History = c.History, Notes = c.Notes, ImportKey = c.ImportKey,
            Name = name, Summary = summary, Status = status.Value, MergedInto = mergedInto, RetiredReason = retired,
            Origin = origin, Scope = scope, Doc = doc, Relations = relations,
        };
    }

    public static TestItem? ReadTestItem(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var id = r.Str("id", true, Ids.T, "T2611_001");
        var c = RdCommon(r, Ids.T, "T2611_001");
        var feature = r.Str("feature", true, Ids.F, "F2611_001");
        var aspect = r.Enum<Aspect>("aspect", true);
        var statement = r.Str("statement", true);
        var basis = RdAnchor(r.Map("basis"));
        var status = r.Enum<RecordStatus>("status", true);
        var mergedInto = r.Str("merged_into", pattern: Ids.T, form: "T2611_001");
        var retired = r.Str("retired_reason");
        var tests = new List<ExistingTest>();
        foreach (var e in r.MapList("existing_tests"))
        {
            var anchor = RdAnchor(e.Map("anchor", true));
            var cert = e.Enum<Certainty>("certainty", true);
            var by = e.Enum<MatchedBy>("matched_by");
            e.Done();
            if (anchor is not null && cert is not null) tests.Add(new ExistingTest(anchor, cert.Value, by));
        }
        var verifs = new List<Verification>();
        foreach (var v in r.MapList("verifications"))
        {
            var by = v.Str("by", true);
            var at = v.Str("at", true, Ids.Timestamp, TsForm);
            var method = v.Enum<VerifyMethod>("method", true);
            var result = v.Enum<VerifyResult>("result", true);
            var note = v.Str("note", allowEmpty: true);
            v.Done();
            if (by is not null && at is not null && method is not null && result is not null) verifs.Add(new Verification(by, at, method.Value, result.Value, note));
        }
        if (status == RecordStatus.Merged && mergedInto is null && !r.Has("merged_into")) r.Fail("merged_into", "status が「統合済み」のときは merged_into（残した ID）が必要です");
        if (status == RecordStatus.Retired && retired is null && !r.Has("retired_reason")) r.Fail("retired_reason", "status が「廃止」のときは retired_reason（理由）が必要です");
        r.Done();
        if (r.Errors > 0 || id is null || feature is null || aspect is null || statement is null || status is null) return null;
        return new TestItem
        {
            Id = id, FormerIds = c.FormerIds, Created = c.Created, Updated = c.Updated, History = c.History, Notes = c.Notes, ImportKey = c.ImportKey,
            Feature = feature, Aspect = aspect.Value, Statement = statement, Basis = basis, Status = status.Value,
            MergedInto = mergedInto, RetiredReason = retired, ExistingTests = tests, Verifications = verifs,
        };
    }

    // =====================================================================================================  読み: 変更要求 C

    static DevItem? RdItem(YReader r)
    {
        var id = r.Str("id", true, Ids.Item, "C2611_004-01");
        var c = RdCommon(r, Ids.Item, "C2611_004-01");
        var kind = r.Enum<ItemKind>("kind", true);
        var summary = r.Str("summary", true);
        var function = r.Str("function", pattern: Ids.F, form: "F2611_001", nullable: true);
        var anchor = RdAnchor(r.Map("anchor"));
        var test = r.Str("test", pattern: Ids.T, form: "T2611_001");
        var document = RdDocRef(r.Map("document"));
        var status = r.Enum<ItemStatus>("status", true);
        var waiting = r.StrList("waiting_for", Ids.Q, "Q2611_001");
        var decidedBy = r.Str("decided_by", pattern: Ids.Alt, form: "Q2611_001-B");
        var reason = r.Str("reason");
        var evidence = new List<Evidence>();
        foreach (var e in r.MapList("evidence"))
        {
            var ek = e.Enum<EvidenceKind>("kind", true);
            var root = e.Str("root");
            var rev = e.Str("rev");
            var rf = e.Str("ref");
            var at = e.Str("at", true, Ids.Timestamp, TsForm);
            e.Done();
            if (ek is not null && at is not null) evidence.Add(new Evidence(ek.Value, root, rev, rf, at));
        }
        Verified? verified = null;
        if (r.Map("verified") is { } v)
        {
            var by = v.Str("by", true);
            var at = v.Str("at", true, Ids.Timestamp, TsForm);
            var method = v.Enum<VerifyMethod>("method", true);
            var note = v.Str("note", allowEmpty: true);
            v.Done();
            if (by is not null && at is not null && method is not null) verified = new Verified(by, at, method.Value, note);
        }
        if (status == ItemStatus.OutOfScope && reason is null && !r.Has("reason")) r.Fail("reason", "status が「対象外」のときは reason（理由）が必要です");
        if (status == ItemStatus.Verified && verified is null && !r.Has("verified")) r.Fail("verified", "status が「確認済み」のときは verified（確認者・日時・方法）が必要です");
        r.Done();
        if (id is null || kind is null || summary is null || status is null) return null;
        return new DevItem
        {
            Id = id, FormerIds = c.FormerIds, Created = c.Created, Updated = c.Updated, History = c.History, Notes = c.Notes, ImportKey = c.ImportKey,
            Kind = kind.Value, Summary = summary, Function = function, Anchor = anchor, Test = test, Document = document,
            Status = status.Value, WaitingFor = waiting, DecidedBy = decidedBy, Reason = reason, Evidence = evidence, Verified = verified,
        };
    }

    static AnalysisRun? RdRun(YReader r)
    {
        var run = r.Int("run", true, 1);
        var at = r.Str("at", true, Ids.Timestamp, TsForm);
        var by = r.Str("by", true);
        var starts = new List<YNode>();
        if (r.Raw("starts") is { } sn)
        {
            if (sn is YSeq ss) starts.AddRange(ss.Items);
            else r.Error("starts", sn.Line, "'starts' は配列で書いてください");
        }
        SourceVersion? source = null;
        if (r.Map("source", true) is { } s)
        {
            var root = s.Str("root", true);
            var vcs = s.Enum<Vcs>("vcs", true);
            var rev = s.Str("rev", allowEmpty: true);
            var dirty = s.Bool("dirty");
            var tree = s.Str("tree", true, Ids.Hash, "v1:0f3a9c51d2e8");
            s.Done();
            if (root is not null && vcs is not null && tree is not null) source = new SourceVersion(root, vcs.Value, rev, dirty, tree);
        }
        AnalyzerInfo? analyzer = null;
        if (r.Map("analyzer", true) is { } a)
        {
            var id = a.Str("id", true);
            var ver = a.Str("version", true);
            var engine = a.Str("engine", allowEmpty: true);
            a.Done();
            if (id is not null && ver is not null) analyzer = new AnalyzerInfo(id, ver, engine);
        }
        RulesInfo? rules = null;
        if (r.Map("rules", true) is { } ru)
        {
            var profile = ru.Str("profile", true);
            var prm = ru.Str("params", true, Ids.Hash, "v1:5a1c0e77b2d4");
            ru.Done();
            if (profile is not null && prm is not null) rules = new RulesInfo(profile, prm);
        }
        InputInfo? input = null;
        if (r.Map("input", true) is { } i)
        {
            var level = i.Enum<InputLevel>("level", true);
            var calls = i.Int("calls", true, 0);
            var unres = i.Int("unresolved_calls", true, 0);
            var missing = i.StrList("missing");
            i.Done();
            if (level is not null && calls is not null && unres is not null) input = new InputInfo(level.Value, calls.Value, unres.Value, missing);
        }
        ResultInfo? result = null;
        if (r.Map("result", true) is { } re)
        {
            var cand = re.Int("candidates", true, 0);
            var shown = re.Int("shown", true, 0);
            var digest = re.Str("digest", true, Ids.Hash, "v1:9be4417cd002");
            re.Done();
            if (cand is not null && shown is not null && digest is not null) result = new ResultInfo(cand.Value, shown.Value, digest);
        }
        r.Done();
        if (run is null || at is null || by is null || source is null || analyzer is null || rules is null || input is null || result is null) return null;
        return new AnalysisRun { Run = run.Value, At = at, By = by, Starts = starts, Source = source, Analyzer = analyzer, Rules = rules, Input = input, Result = result };
    }

    static Screening? RdScreening(YReader r)
    {
        ScreeningTarget? target = null;
        if (r.Map("target", true) is { } t)
        {
            var feature = t.Str("feature", pattern: Ids.F, form: "F2611_001");
            var test = t.Str("test", pattern: Ids.T, form: "T2611_001");
            var anchor = RdAnchor(t.Map("anchor"));
            var document = RdDocRef(t.Map("document"));
            var n = (feature is null ? 0 : 1) + (test is null ? 0 : 1) + (anchor is null ? 0 : 1) + (document is null ? 0 : 1);
            if (n != 1 && t.Errors == 0) t.Error("", t.Line, "target には feature・test・anchor・document のうち 1 つだけを書いてください");
            t.Done();
            target = new ScreeningTarget(feature, test, anchor, document);
        }
        var run = r.Int("run", min: 1);
        var distance = r.Int("distance", min: 0);
        var why = r.Str("why");
        var decision = r.Enum<Decision>("decision", true);
        var reason = r.Str("reason");
        var item = r.Str("item", pattern: Ids.Item, form: "C2611_004-01");
        var decided = RdStamp(r.Map("decided", true));
        if (decision == Decision.Excluded && reason is null && !r.Has("reason")) r.Fail("reason", "decision が「対象外」のときは reason（理由 1 行）が必要です");
        if (decision == Decision.Target && item is null && !r.Has("item")) r.Fail("item", "decision が「対象」のときは item（附番した開発アイテムの ID）が必要です");
        r.Done();
        if (target is null || decision is null || decided is null) return null;
        return new Screening { Target = target, Run = run, Distance = distance, Why = why, Decision = decision.Value, Reason = reason, Item = item, Decided = decided };
    }

    public static ChangeRequest? ReadChangeRequest(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var id = r.Str("id", true, Ids.C, "C2611_004");
        var c = RdCommon(r, Ids.C, "C2611_004");
        var title = r.Str("title", true);
        var background = r.Str("background", allowEmpty: true);
        var status = r.Enum<CrStatus>("status", true);
        var starts = new List<StartSpec>();
        foreach (var s in r.MapList("starts"))
        {
            var kind = s.Enum<StartKind>("kind", true);
            var feature = s.Str("feature", pattern: Ids.F, form: "F2611_001");
            var keyword = s.Str("keyword");
            var anchor = RdAnchor(s.Map("anchor"));
            s.Done();
            if (kind is not null) starts.Add(new StartSpec(kind.Value, feature, keyword, anchor));
        }
        var questions = r.StrList("questions", Ids.Q, "Q2611_001");
        var extRefs = r.StrList("external_refs");
        var runs = r.MapList("analysis_runs").Select(RdRun).OfType<AnalysisRun>().ToList();
        var screening = r.MapList("screening").Select(RdScreening).OfType<Screening>().ToList();
        var items = r.MapList("items").Select(RdItem).OfType<DevItem>().ToList();
        Closed? closed = null;
        if (r.Map("closed") is { } cl)
        {
            var by = cl.Str("by", true);
            var at = cl.Str("at", true, Ids.Timestamp, TsForm);
            var forced = cl.Bool("forced");
            var reason = cl.Str("reason");
            cl.Done();
            if (by is not null && at is not null) closed = new Closed(by, at, forced, reason);
        }
        if (status is CrStatus.Done or CrStatus.Cancelled && closed is null && !r.Has("closed")) r.Fail("closed", "status が「完了」「中止」のときは closed（誰がいつ閉じたか）が必要です");
        if (status == CrStatus.Cancelled && closed is not null && closed.Reason is null) r.Fail("closed", "status が「中止」のときは closed.reason（理由）が必要です");
        r.Done();
        if (r.Errors > 0 || id is null || title is null || status is null) return null;
        return new ChangeRequest
        {
            Id = id, FormerIds = c.FormerIds, Created = c.Created, Updated = c.Updated, History = c.History, Notes = c.Notes, ImportKey = c.ImportKey,
            Title = title, Background = background, Status = status.Value, Starts = starts, Questions = questions, ExternalRefs = extRefs,
            AnalysisRuns = runs, Screening = screening, Items = items, Closed = closed,
        };
    }

    // =====================================================================================================  読み: 協議事項 Q

    static PersonAt? RdPersonAt(YReader? r)
    {
        if (r is null) return null;
        var by = r.Str("by");
        var at = r.Str("at", pattern: new Regex($"{Ids.Date}|{Ids.Timestamp}"));
        // 日付（YYYY-MM-DD）か日時のどちらでもよい
        r.Done();
        return new PersonAt(by, at);
    }

    static string? WhenStr(YReader r, string key)
    {
        var e = r.Str(key, true);
        if (e is not null && !Ids.Date.IsMatch(e) && !Ids.Timestamp.IsMatch(e)) { r.Fail(key, $"'{key}' は日付（2026-11-05）か日時（{TsForm}）で書いてください"); return null; }
        return e;
    }

    public static Discussion? ReadDiscussion(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var id = r.Str("id", true, Ids.Q, "Q2611_001");
        var c = RdCommon(r, Ids.Q, "Q2611_001");
        var title = r.Str("title", true);
        var question = r.Str("question", allowEmpty: true);
        PersonAt? asked = null;
        if (r.Map("asked") is { } a)
        {
            var by = a.Str("by");
            var at = a.Has("at") ? WhenStr(a, "at") : null;
            a.Done();
            asked = new PersonAt(by, at);
        }
        var answer = r.Str("answer", allowEmpty: true);
        PersonAt? answered = null;
        if (r.Map("answered") is { } an)
        {
            var by = an.Str("by");
            var at = an.Has("at") ? WhenStr(an, "at") : null;
            an.Done();
            answered = new PersonAt(by, at);
        }
        var status = r.Enum<QStatus>("status", true);
        var parent = r.Str("parent", pattern: Ids.Q, form: "Q2611_001");
        QSource? source = null;
        if (r.Map("source") is { } s)
        {
            var kind = s.Enum<QSourceKind>("kind", true);
            var f = s.Str("file");
            var sheet = s.Str("sheet");
            var row = s.Int("row", min: 1);
            var no = s.Str("no");
            var hash = s.Str("hash", pattern: Ids.Hash, form: "v1:0f3a9c51d2e8");
            s.Done();
            if (kind is not null) source = new QSource(kind.Value, f, sheet, row, no, hash);
        }
        var alts = new List<Alternative>();
        foreach (var al in r.MapList("alternatives"))
        {
            var aid = al.Str("id", true, Ids.Alt, "Q2611_001-A");
            var summary = al.Str("summary", true);
            var pros = al.Str("pros", allowEmpty: true);
            var cons = al.Str("cons", allowEmpty: true);
            var by = al.Str("proposed_by");
            var at = al.Str("proposed_at", pattern: Ids.Date, form: "2026-11-05");
            var outcome = al.Enum<Outcome>("outcome");
            var rej = al.Str("rejected_reason");
            if (outcome == Outcome.Rejected && rej is null && !al.Has("rejected_reason")) al.Fail("rejected_reason", "outcome が「不採用」のときは rejected_reason（理由）が必要です");
            al.Done();
            if (aid is not null && summary is not null) alts.Add(new Alternative { Id = aid, Summary = summary, Pros = pros, Cons = cons, ProposedBy = by, ProposedAt = at, Outcome = outcome, RejectedReason = rej });
        }
        QDecision? decision = null;
        if (r.Map("decision") is { } dc)
        {
            var alt = dc.Str("alternative", true, Ids.Alt, "Q2611_001-A");
            var by = dc.Str("by", true);
            var at = dc.Has("at") ? WhenStr(dc, "at") : null;
            if (!dc.Has("at")) dc.Fail("at", "必須の項目 'at' がありません");
            var note = dc.Str("note", allowEmpty: true);
            dc.Done();
            if (alt is not null && by is not null && at is not null) decision = new QDecision(alt, by, at, note);
        }
        Deferred? deferred = null;
        if (r.Map("deferred") is { } df)
        {
            var until = df.Str("until", pattern: Ids.Date, form: "2026-12-01");
            var reason = df.Str("reason");
            df.Done();
            deferred = new Deferred(until, reason);
        }
        var withdrawn = r.Str("withdrawn_reason");
        var refs = new List<QRef>();
        foreach (var rf in r.MapList("refs"))
        {
            var to = rf.Str("to", true, Ids.Any, "F2611_001");
            if (to is not null && !Ids.F.IsMatch(to) && !Ids.T.IsMatch(to)) rf.Fail("to", "refs の相手は機能 F か検査事項 T の ID にしてください");
            var cert = rf.Enum<Certainty>("certainty", true);
            var basis = rf.Enum<RefBasis>("basis");
            rf.Done();
            if (to is not null && cert is not null) refs.Add(new QRef(to, cert.Value, basis));
        }
        var related = new List<QRelated>();
        foreach (var rl in r.MapList("related"))
        {
            var to = rl.Str("to", true, Ids.Any, "Q2611_001");
            if (to is not null && !Ids.Q.IsMatch(to) && !Ids.F.IsMatch(to)) rl.Fail("to", "related の相手は協議 Q か機能 F の ID にしてください");
            var kind = rl.Enum<RelatedKind>("kind", true);
            var by = rl.Str("by", true);
            var at = rl.Str("at", true, Ids.Timestamp, TsForm);
            var note = rl.Str("note", allowEmpty: true);
            rl.Done();
            if (to is not null && kind is not null && by is not null && at is not null) related.Add(new QRelated(to, kind.Value, by, at, note));
        }
        NeedsReview? needs = null;
        if (r.Map("needs_review") is { } nr)
        {
            var reason = nr.Str("reason", true);
            var at = nr.Str("at", true, Ids.Timestamp, TsForm);
            nr.Done();
            if (reason is not null && at is not null) needs = new NeedsReview(reason, at);
        }
        if (status == QStatus.Decided && decision is null && !r.Has("decision")) r.Fail("decision", "status が「決定」のときは decision（採用した案・決めた人・日時）が必要です");
        if (status == QStatus.Withdrawn && withdrawn is null && !r.Has("withdrawn_reason")) r.Fail("withdrawn_reason", "status が「取り下げ」のときは withdrawn_reason（理由）が必要です");
        if (status == QStatus.Deferred && deferred is null && !r.Has("deferred")) r.Fail("deferred", "status が「保留」のときは deferred（いつまで・理由）が必要です");
        r.Done();
        if (r.Errors > 0 || id is null || title is null || status is null) return null;
        return new Discussion
        {
            Id = id, FormerIds = c.FormerIds, Created = c.Created, Updated = c.Updated, History = c.History, Notes = c.Notes, ImportKey = c.ImportKey,
            Title = title, Question = question, Asked = asked, Answer = answer, Answered = answered, Status = status.Value, Parent = parent,
            Source = source, Alternatives = alts, Decision = decision, Deferred = deferred, WithdrawnReason = withdrawn, Refs = refs, Related = related, NeedsReview = needs,
        };
    }

    // =====================================================================================================  読み: 設定・採番

    public static LedgerConfig? ReadLedgerConfig(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var schema = r.Int("schema", true);
        if (schema is not null && schema != 1) r.Fail("schema", $"schema は 1 です（この台帳は {schema}。このツールが読めるのは 1）");
        var system = r.Str("system", true);
        var mode = r.Enum<LedgerMode>("mode") ?? LedgerMode.Solo;
        var roots = new List<RootConfig>();
        foreach (var rr in r.MapList("roots", true))
        {
            var name = rr.Str("name", true, RootName, "app");
            var scm = rr.Enum<Vcs>("scm", true);
            var langs = new List<Lang>();
            foreach (var l in rr.StrList("lang"))
            {
                if (Jp.TryParse<Lang>(l, out var lv)) langs.Add(lv);
                else rr.Fail("lang", $"言語 '{l}' は使えません（使える値: {string.Join("／", Jp.Names<Lang>())}）");
            }
            var exclude = rr.StrList("exclude");
            var path = rr.Str("path");
            rr.Done();
            if (name is not null && scm is not null) roots.Add(new RootConfig(name, scm.Value, langs, exclude, path));
        }
        if (roots.Count == 0 && r.Has("roots") && r.Errors == 0) r.Fail("roots", "roots には 1 つ以上の root が必要です");
        var names = roots.Select(x => x.Name).ToList();
        if (names.Count != names.Distinct().Count()) r.Fail("roots", "root の名前が重複しています");
        var prefixes = new Dictionary<string, string>();
        foreach (var e in r.Entries("prefixes"))
        {
            if (!PrefixKey.IsMatch(e.Key)) r.Error("prefixes", e.Line, $"接頭辞 '{e.Key}' は足せません（F・T・C・Q は固定。A〜Z の 1 文字）");
            else if (e.Value is YScalar { Kind: YKind.Str, Text.Length: > 0 } sc) prefixes[e.Key] = sc.Text!;
            else r.Error("prefixes", e.Line, $"接頭辞 '{e.Key}' の説明は文字列で書いてください");
        }
        r.Done();
        if (r.Errors > 0 || schema is null || system is null) return null;
        return new LedgerConfig { Schema = schema.Value, System = system, Mode = mode, Roots = roots, Prefixes = prefixes };
    }

    public static LocalConfig? ReadLocalConfig(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        string? user = null;
        if (r.Map("user") is { } u)
        {
            user = u.Str("name", true);
            u.Done();
        }
        var roots = new Dictionary<string, string>();
        foreach (var e in r.Entries("roots"))
        {
            if (e.Value is YScalar { Kind: YKind.Str, Text.Length: > 0 } sc) roots[e.Key] = sc.Text!;
            else r.Error("roots", e.Line, $"root '{e.Key}' のパスは文字列で書いてください");
        }
        VerifyStateScope? ss = null;
        if (r.Map("verify") is { } v)
        {
            if (v.Map("statescope") is { } s)
            {
                ss = new VerifyStateScope(s.Str("index", false), s.Str("runs", false), s.Str("root", false), s.Has("harness") ? s.StrList("harness") : null);
                s.Done();
            }
            v.Done();
        }
        r.Done();
        return r.Errors > 0 ? null : new LocalConfig(user, roots, ss);
    }

    public static Seq? ReadSeq(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var counters = new Dictionary<string, IReadOnlyDictionary<string, long>>();
        if (!r.Has("counters")) r.Fail("counters", "必須の項目 'counters' がありません");
        foreach (var e in r.Entries("counters"))
        {
            if (!CounterPrefix.IsMatch(e.Key)) { r.Error("counters", e.Line, $"接頭辞 '{e.Key}' は A〜Z の 1 文字にしてください"); continue; }
            if (e.Value is not YMap ym) { r.Error($"counters.{e.Key}", e.Line, "年月ごとの通番を「\"2611\": 12」の形で書いてください"); continue; }
            var inner = new Dictionary<string, long>();
            foreach (var ye in ym.Entries)
            {
                if (!CounterYm.IsMatch(ye.Key)) r.Error($"counters.{e.Key}", ye.Line, $"年月 '{ye.Key}' は 4 桁の数字（YYMM）にしてください");
                else if (ye.Value is YScalar { Kind: YKind.Int, Int: >= 0 } n) inner[ye.Key] = n.Int;
                else r.Error($"counters.{e.Key}.{ye.Key}", ye.Line, "通番は 0 以上の整数で書いてください");
            }
            counters[e.Key] = inner;
        }
        var temp = new Dictionary<string, string>();
        foreach (var e in r.Entries("temp_ids"))
        {
            if (e.Value is YScalar { Kind: YKind.Str } sc && Ids.Any.IsMatch(sc.Text ?? "")) temp[e.Key] = sc.Text!;
            else r.Error("temp_ids", e.Line, $"仮 ID '{e.Key}' の正式な ID が正しくありません");
        }
        r.Done();
        return r.Errors > 0 ? null : new Seq(counters, temp);
    }

    // =====================================================================================================  書き

    static YMap W(Stamp s) => new YBuilder().Str("by", s.By).Str("at", s.At).Build();

    static YMap W(Anchor a) => new YBuilder().Str("root", a.Root).Str("file", a.File).Enum("kind", a.Kind).Str("symbol", a.Symbol)
        .Str("hash", a.Hash).Str("rev", a.Rev).Str("locator", a.Locator).Build();

    static YMap W(DocumentRef d) => new YBuilder().Str("root", d.Root).Str("file", d.File).Str("section", d.Section).Build();

    static YMap W(HistoryEntry h) => new YBuilder().Str("at", h.At).Str("by", h.By).Str("field", h.Field).StrOrNull("from", h.From)
        .StrOrNull("to", h.To).Enum("cause", h.Cause).Str("ref", h.Ref).Str("reason", h.Reason).Build();

    static YBuilder Head(YBuilder b, Entity e) => b.Str("id", e.Id).StrList("former_ids", e.FormerIds);

    static YBuilder Tail(YBuilder b, Entity e) => b.Str("notes", e.Notes).Str("import_key", e.ImportKey).Node("created", e.Created is null ? null : W(e.Created))
        .Node("updated", e.Updated is null ? null : W(e.Updated)).List("history", e.History, h => W(h));

    static YMap W(Relation r) => new YBuilder().Enum("type", r.Type).Str("to", r.To)
        .Node("to_data", r.ToData is null ? null : new YBuilder().Enum("kind", r.ToData.Kind).Str("name", r.ToData.Name).Build())
        .Enum("certainty", r.Certainty).Str("basis", r.Basis).Node("decided", r.Decided is null ? null : W(r.Decided)).Build();

    public static YMap Write(Feature f)
    {
        var b = Head(new YBuilder(), f).Str("name", f.Name).Str("summary", f.Summary).Enum("status", f.Status)
            .Str("merged_into", f.MergedInto).Str("retired_reason", f.RetiredReason);
        if (f.Origin is { } o) b.Node("origin", new YBuilder().Enum("kind", o.Kind).Str("run", o.Run).Str("note", o.Note).Build());
        if (f.Scope is { } s && (s.Entries.Count + s.Include.Count + s.Exclude.Count) > 0)
            b.Node("scope", new YBuilder()
                .List("entries", s.Entries, e => new YBuilder().Node("anchor", W(e.Anchor)).Enum("kind", e.Kind).Enum("certainty", e.Certainty).Build())
                .List("include", s.Include, a => W(a)).List("exclude", s.Exclude, a => W(a)).Build());
        if (f.Doc is { } d) b.Node("doc", new YBuilder().Enum("state", d.State).List("refs", d.Refs, x => W(x)).Build());
        b.List("relations", f.Relations, r => W(r));
        return Tail(b, f).Build();
    }

    public static YMap Write(TestItem t)
    {
        var b = Head(new YBuilder(), t).Str("feature", t.Feature).Enum("aspect", t.Aspect).Str("statement", t.Statement)
            .Node("basis", t.Basis is null ? null : W(t.Basis)).Enum("status", t.Status).Str("merged_into", t.MergedInto).Str("retired_reason", t.RetiredReason)
            .List("existing_tests", t.ExistingTests, e => new YBuilder().Node("anchor", W(e.Anchor)).Enum("certainty", e.Certainty).Enum("matched_by", e.MatchedBy).Build())
            .List("verifications", t.Verifications, v => new YBuilder().Str("by", v.By).Str("at", v.At).Enum("method", v.Method).Enum("result", v.Result).Str("note", v.Note).Build());
        return Tail(b, t).Build();
    }

    static YMap W(DevItem i)
    {
        var b = Head(new YBuilder(), i).Enum("kind", i.Kind).Str("summary", i.Summary).Str("function", i.Function)
            .Node("anchor", i.Anchor is null ? null : W(i.Anchor)).Str("test", i.Test).Node("document", i.Document is null ? null : W(i.Document))
            .Enum("status", i.Status).StrList("waiting_for", i.WaitingFor).Str("decided_by", i.DecidedBy).Str("reason", i.Reason)
            .List("evidence", i.Evidence, e => new YBuilder().Enum("kind", e.Kind).Str("root", e.Root).Str("rev", e.Rev).Str("ref", e.Ref).Str("at", e.At).Build())
            .Node("verified", i.Verified is null ? null : new YBuilder().Str("by", i.Verified.By).Str("at", i.Verified.At).Enum("method", i.Verified.Method).Str("note", i.Verified.Note).Build());
        return Tail(b, i).Build();
    }

    static YMap W(AnalysisRun r)
    {
        var b = new YBuilder().Int("run", r.Run).Str("at", r.At).Str("by", r.By).List("starts", r.Starts, n => n)
            .Node("source", new YBuilder().Str("root", r.Source.Root).Enum("vcs", r.Source.Vcs).Str("rev", r.Source.Rev).Bool("dirty", r.Source.Dirty).Str("tree", r.Source.Tree).Build())
            .Node("analyzer", new YBuilder().Str("id", r.Analyzer.Id).Str("version", r.Analyzer.Version).Str("engine", r.Analyzer.Engine).Build())
            .Node("rules", new YBuilder().Str("profile", r.Rules.Profile).Str("params", r.Rules.Params).Build())
            .Node("input", new YBuilder().Enum("level", r.Input.Level).Int("calls", r.Input.Calls).Int("unresolved_calls", r.Input.UnresolvedCalls).StrList("missing", r.Input.Missing).Build())
            .Node("result", new YBuilder().Int("candidates", r.Result.Candidates).Int("shown", r.Result.Shown).Str("digest", r.Result.Digest).Build());
        return b.Build();
    }

    static YMap W(Screening s)
    {
        var t = new YBuilder().Str("feature", s.Target.Feature).Str("test", s.Target.Test)
            .Node("anchor", s.Target.Anchor is null ? null : W(s.Target.Anchor)).Node("document", s.Target.Document is null ? null : W(s.Target.Document)).Build();
        return new YBuilder().Node("target", t).Int("run", s.Run).Int("distance", s.Distance).Str("why", s.Why).Enum("decision", s.Decision)
            .Str("reason", s.Reason).Str("item", s.Item).Node("decided", W(s.Decided)).Build();
    }

    public static YMap WriteStart(StartSpec s) =>
        new YBuilder().Enum("kind", s.Kind).Str("feature", s.Feature).Str("keyword", s.Keyword).Node("anchor", s.Anchor is null ? null : W(s.Anchor)).Build();

    public static YMap Write(ChangeRequest c)
    {
        var b = Head(new YBuilder(), c).Str("title", c.Title).Str("background", c.Background).Enum("status", c.Status)
            .List("starts", c.Starts, s => WriteStart(s))
            .StrList("questions", c.Questions).StrList("external_refs", c.ExternalRefs)
            .List("analysis_runs", c.AnalysisRuns, r => W(r)).List("screening", c.Screening, s => W(s)).List("items", c.Items, i => W(i))
            .Node("closed", c.Closed is null ? null : new YBuilder().Str("by", c.Closed.By).Str("at", c.Closed.At).Bool("forced", c.Closed.Forced).Str("reason", c.Closed.Reason).Build());
        return Tail(b, c).Build();
    }

    public static YMap Write(Discussion q)
    {
        static YMap? P(PersonAt? p) => p is null ? null : new YBuilder().Str("by", p.By).Str("at", p.At).Build();
        var b = Head(new YBuilder(), q).Str("title", q.Title).Str("question", q.Question).Node("asked", P(q.Asked)).Str("answer", q.Answer)
            .Node("answered", P(q.Answered)).Enum("status", q.Status).Str("parent", q.Parent)
            .Node("source", q.Source is null ? null : new YBuilder().Enum("kind", q.Source.Kind).Str("file", q.Source.File).Str("sheet", q.Source.Sheet).Int("row", q.Source.Row).Str("no", q.Source.No).Str("hash", q.Source.Hash).Build())
            .List("alternatives", q.Alternatives, a => new YBuilder().Str("id", a.Id).Str("summary", a.Summary).Str("pros", a.Pros).Str("cons", a.Cons)
                .Str("proposed_by", a.ProposedBy).Str("proposed_at", a.ProposedAt).Enum("outcome", a.Outcome).Str("rejected_reason", a.RejectedReason).Build())
            .Node("decision", q.Decision is null ? null : new YBuilder().Str("alternative", q.Decision.Alternative).Str("by", q.Decision.By).Str("at", q.Decision.At).Str("note", q.Decision.Note).Build())
            .Node("deferred", q.Deferred is null ? null : new YBuilder().Str("until", q.Deferred.Until).Str("reason", q.Deferred.Reason).Build())
            .Str("withdrawn_reason", q.WithdrawnReason)
            .List("refs", q.Refs, r => new YBuilder().Str("to", r.To).Enum("certainty", r.Certainty).Enum("basis", r.Basis).Build())
            .List("related", q.Related, x => new YBuilder().Str("to", x.To).Enum("kind", x.Kind).Str("by", x.By).Str("at", x.At).Str("note", x.Note).Build())
            .Node("needs_review", q.NeedsReview is null ? null : new YBuilder().Str("reason", q.NeedsReview.Reason).Str("at", q.NeedsReview.At).Build());
        return Tail(b, q).Build();
    }

    public static YMap Write(LedgerConfig c)
    {
        var b = new YBuilder().Int("schema", c.Schema).Str("system", c.System).Enum("mode", c.Mode)
            .List("roots", c.Roots, r => new YBuilder().Str("name", r.Name).Enum("scm", r.Scm)
                .Node("lang", r.Lang.Count == 0 ? null : Seq(r.Lang.Select(Jp.Name)))
                .Node("exclude", r.Exclude.Count == 0 ? null : Seq(r.Exclude)).Str("path", r.Path).Build());
        if (c.Prefixes.Count > 0)
        {
            var m = new YMap();
            foreach (var (k, v) in c.Prefixes.OrderBy(x => x.Key, StringComparer.Ordinal)) m.Add(k, YScalar.Str(v));
            b.Node("prefixes", m);
        }
        return b.Build();
    }

    static YSeq Seq(IEnumerable<string> items)
    {
        var s = new YSeq();
        foreach (var i in items) s.Items.Add(YScalar.Str(i));
        return s;
    }

    public static YMap Write(LocalConfig l)
    {
        var b = new YBuilder();
        if (l.UserName is not null) b.Node("user", new YBuilder().Str("name", l.UserName).Build());
        if (l.Roots.Count > 0)
        {
            var m = new YMap();
            foreach (var (k, v) in l.Roots.OrderBy(x => x.Key, StringComparer.Ordinal)) m.Add(k, YScalar.Str(v));
            b.Node("roots", m);
        }
        if (l.StateScope is { } ss)
        {
            var sb = new YBuilder();
            if (ss.Index is not null) sb.Str("index", ss.Index);
            if (ss.Runs is not null) sb.Str("runs", ss.Runs);
            if (ss.Root is not null) sb.Str("root", ss.Root);
            if (ss.Harness is { Count: > 0 } h) sb.StrList("harness", h);
            b.Node("verify", new YBuilder().Node("statescope", sb.Build()).Build());
        }
        return b.Build();
    }

    public static YMap Write(Seq s)
    {
        var counters = new YMap();
        foreach (var (p, inner) in s.Counters.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var m = new YMap();
            foreach (var (ym, n) in inner.OrderBy(x => x.Key, StringComparer.Ordinal)) m.Add(ym, YScalar.Num(n));
            counters.Add(p, m);
        }
        var b = new YBuilder().Node("counters", counters);
        if (s.TempIds.Count > 0)
        {
            var m = new YMap();
            foreach (var (k, v) in s.TempIds.OrderBy(x => x.Key, StringComparer.Ordinal)) m.Add(k, YScalar.Str(v));
            b.Node("temp_ids", m);
        }
        return b.Build();
    }
}
