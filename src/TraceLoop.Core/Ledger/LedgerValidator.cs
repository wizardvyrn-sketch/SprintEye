namespace TraceLoop.Core.Ledger;

/// <summary>
/// 台帳の整合性の検査（spec 03 §3.6.12、04 章 §4.5）。読み込み時の診断（LedgerSnapshot.Diags）に、記録どうしの関係の規則を足す。
/// ソースとの照合（anchor のハッシュ・見失い・洗い出しが古い）は解析結果が要るので、スキャンの実装（MVP 順 1 の続き・順 2）で足す。
/// 指摘のメッセージには ID・項目名だけを入れる（題名・本文は入れない）。
/// </summary>
public static class LedgerValidator
{
    public static List<Diag> Validate(LedgerSnapshot s)
    {
        var res = new List<Diag>();
        if (!s.Loadable) return res;

        string FileFor(string id) => s.FileOf.TryGetValue(id, out var f) ? f : id;
        void Add(Severity sev, string code, string owner, string path, string msg) => res.Add(new Diag(sev, code, FileFor(owner), path, 0, msg));

        // ---- 参照できる ID の一覧（親の記録・開発アイテム・案・古い ID）----
        var known = new HashSet<string>(s.PresentIds);
        foreach (var e in s.Features.Values) foreach (var f in e.FormerIds) known.Add(f);
        foreach (var e in s.TestItems.Values) foreach (var f in e.FormerIds) known.Add(f);
        foreach (var c in s.ChangeRequests.Values) { foreach (var f in c.FormerIds) known.Add(f); foreach (var i in c.Items) known.Add(i.Id); }
        foreach (var q in s.Discussions.Values) { foreach (var f in q.FormerIds) known.Add(f); foreach (var a in q.Alternatives) known.Add(a.Id); }

        void Exists(string owner, string path, string? id)
        {
            if (id is not null && !known.Contains(id)) Add(Severity.Error, "E_REF", owner, path, $"存在しない ID です: {id}");
        }

        // 廃止・統合済みの F・T を、有効な記録が参照している → 付け替えの提案
        void Retired(string owner, string path, string? id)
        {
            if (id is null) return;
            if (s.Features.TryGetValue(id, out var f) && f.Status != RecordStatus.Active)
                Add(Severity.Warning, "W_RETIRED", owner, path, $"{Jp.Name(f.Status)}の機能 {id} を参照しています{(f.MergedInto is null ? "" : $"（{f.MergedInto} へ付け替えを提案）")}");
            if (s.TestItems.TryGetValue(id, out var t) && t.Status != RecordStatus.Active)
                Add(Severity.Warning, "W_RETIRED", owner, path, $"{Jp.Name(t.Status)}の検査事項 {id} を参照しています{(t.MergedInto is null ? "" : $"（{t.MergedInto} へ付け替えを提案）")}");
        }

        // ---- 機能 F ----
        foreach (var f in s.Features.Values)
        {
            Exists(f.Id, "merged_into", f.MergedInto);
            foreach (var (r, i) in f.Relations.Select((r, i) => (r, i))) Exists(f.Id, $"relations[{i}].to", r.To);
        }

        // ---- 検査事項 T ----
        foreach (var t in s.TestItems.Values)
        {
            Exists(t.Id, "feature", t.Feature);
            Exists(t.Id, "merged_into", t.MergedInto);
            if (t.Status == RecordStatus.Active) Retired(t.Id, "feature", t.Feature);
        }

        // ---- 変更要求 C ----
        var altsOf = s.Discussions.Values.SelectMany(q => q.Alternatives.Select(a => (Alt: a, Q: q))).ToDictionary(x => x.Alt.Id, x => x.Q);
        foreach (var c in s.ChangeRequests.Values)
        {
            foreach (var (st, i) in c.Starts.Select((x, i) => (x, i))) { Exists(c.Id, $"starts[{i}].feature", st.Feature); Retired(c.Id, $"starts[{i}].feature", st.Feature); }
            foreach (var (q, i) in c.Questions.Select((x, i) => (x, i))) Exists(c.Id, $"questions[{i}]", q);

            // analysis_runs: run は 1 から欠番なく増える
            for (int i = 0; i < c.AnalysisRuns.Count; i++)
                if (c.AnalysisRuns[i].Run != i + 1)
                {
                    Add(Severity.Error, "E_RULE", c.Id, $"analysis_runs[{i}].run", $"run は 1 から欠番なく増える決まりです（{i + 1} 番目の run が {c.AnalysisRuns[i].Run}）");
                    break;
                }
            var runs = c.AnalysisRuns.ToDictionary(r => r.Run, r => r);

            var itemIds = new HashSet<string>();
            foreach (var (it, i) in c.Items.Select((x, i) => (x, i)))
            {
                var p = $"items[{i}]";
                if (!itemIds.Add(it.Id)) Add(Severity.Error, "E_ID", c.Id, $"{p}.id", $"開発アイテムの ID が重複しています: {it.Id}");
                if (Ids.ParentOfItem(it.Id) != c.Id) Add(Severity.Error, "E_ID", c.Id, $"{p}.id", $"開発アイテムの ID {it.Id} の親が {c.Id} ではありません");
                Exists(c.Id, $"{p}.function", it.Function); Exists(c.Id, $"{p}.test", it.Test);
                foreach (var (w, j) in it.WaitingFor.Select((x, j) => (x, j))) Exists(c.Id, $"{p}.waiting_for[{j}]", w);
                Exists(c.Id, $"{p}.decided_by", it.DecidedBy);
                if (it.Status != ItemStatus.OutOfScope) { Retired(c.Id, $"{p}.function", it.Function); Retired(c.Id, $"{p}.test", it.Test); }

                // decided_by が指す案は、決定済みの協議で採用された案であること
                if (it.DecidedBy is { } alt && altsOf.TryGetValue(alt, out var dq))
                    if (dq.Status != QStatus.Decided || dq.Decision?.Alternative != alt)
                        Add(Severity.Error, "E_RULE", c.Id, $"{p}.decided_by", $"{alt} は、決定済みの協議で採用された案ではありません（{dq.Id} の状態: {Jp.Name(dq.Status)}{(dq.Decision is { } dd ? $"、採用: {dd.Alternative}" : "")}）");

                // 協議待ち・未着手と協議の状態
                foreach (var qid in it.WaitingFor)
                    if (s.Discussions.TryGetValue(qid, out var wq))
                    {
                        if (wq.Status is QStatus.Decided or QStatus.Answered or QStatus.Withdrawn && it.Status == ItemStatus.Waiting)
                            Add(Severity.Warning, "W_RELEASE", c.Id, $"{p}.status", $"{qid} は「{Jp.Name(wq.Status)}」なのに、{it.Id} が「協議待ち」のままです（解除漏れ）");
                        else if (wq.Status == QStatus.Decided && it.Status == ItemStatus.NotStarted)
                            Add(Severity.Info, "I_DECIDED_NOT_STARTED", c.Id, $"{p}.status", $"{qid} は決定済みですが、{it.Id} は未着手です");
                        else if (wq.Status is QStatus.Unanswered or QStatus.Proposed && it.Status == ItemStatus.Waiting)
                            Add(Severity.Info, "I_BLOCKED", c.Id, $"{p}.status", $"{qid}（{Jp.Name(wq.Status)}）が {it.Id} を止めています");
                    }
            }

            foreach (var (sc, i) in c.Screening.Select((x, i) => (x, i)))
            {
                var p = $"screening[{i}]";
                Exists(c.Id, $"{p}.target.feature", sc.Target.Feature); Exists(c.Id, $"{p}.target.test", sc.Target.Test);
                if (sc.Item is not null && !itemIds.Contains(sc.Item))
                    Add(Severity.Error, "E_REF", c.Id, $"{p}.item", $"screening が指すアイテム {sc.Item} が、この変更要求の items にありません");
                if (sc.Run is { } rn)
                {
                    if (!runs.TryGetValue(rn, out var run))
                        Add(Severity.Error, "E_REF", c.Id, $"{p}.run", $"screening が指す洗い出しの実行 run={rn} が analysis_runs にありません");
                    else if (run.Input.Level != InputLevel.Good)
                        Add(Severity.Warning, "W_INPUT", c.Id, $"{p}.run", $"洗い出し run={rn} の解析の入力の品質が「{Jp.Name(run.Input.Level)}」です。この実行で振り分けた結果は取りこぼしがありえます");
                }
            }

            // 完了判定（導出）: すべてのアイテムが「確認済み」か「対象外」。満たさずに閉じたなら forced が要る
            if (c.Status == CrStatus.Done && c.Closed is { } cl && cl.Forced != true && c.Items.Any(i => i.Status is not (ItemStatus.Verified or ItemStatus.OutOfScope)))
                Add(Severity.Error, "E_RULE", c.Id, "closed", $"完了判定（すべてのアイテムが「確認済み」か「対象外」）を満たしていないのに、強制して閉じた印（closed.forced）がありません");
        }

        // ---- 協議事項 Q ----
        foreach (var q in s.Discussions.Values)
        {
            Exists(q.Id, "parent", q.Parent);
            if (q.Parent == q.Id) Add(Severity.Error, "E_RULE", q.Id, "parent", "parent が自分自身です");
            var relTo = new HashSet<string>();
            foreach (var (rl, ri) in q.Related.Select((x, i) => (x, i)))
            {
                Exists(q.Id, $"related[{ri}].to", rl.To);
                if (rl.To == q.Id) Add(Severity.Error, "E_RULE", q.Id, $"related[{ri}].to", "related の相手が自分自身です");
                if (!relTo.Add(rl.To)) Add(Severity.Error, "E_RULE", q.Id, $"related[{ri}].to", $"related に同じ相手 {rl.To} が重複しています（相手ごとに 1 件。更新は上書き）");
            }
            foreach (var (r, i) in q.Refs.Select((x, i) => (x, i))) { Exists(q.Id, $"refs[{i}].to", r.To); Retired(q.Id, $"refs[{i}].to", r.To); }
            var altIds = new HashSet<string>();
            foreach (var (a, i) in q.Alternatives.Select((x, i) => (x, i)))
            {
                if (!altIds.Add(a.Id)) Add(Severity.Error, "E_ID", q.Id, $"alternatives[{i}].id", $"案の ID が重複しています: {a.Id}");
                if (Ids.ParentOfAlt(a.Id) != q.Id) Add(Severity.Error, "E_ID", q.Id, $"alternatives[{i}].id", $"案の ID {a.Id} の親が {q.Id} ではありません");
            }
            if (q.Decision is { } dc && !altIds.Contains(dc.Alternative))
                Add(Severity.Error, "E_REF", q.Id, "decision.alternative", $"decision が指す案 {dc.Alternative} が、この協議の alternatives にありません");
        }

        // ---- seq.yml: 通番より大きい ID ----
        if (s.Seq is { } seq)
        {
            var maxes = new Dictionary<(char, string), (long N, string Id)>();
            foreach (var id in s.PresentIds)
                if (Ids.TryParse(id, out var pfx, out var ym, out var n) && (!maxes.TryGetValue((pfx, ym), out var cur) || n > cur.N)) maxes[(pfx, ym)] = (n, id);
            foreach (var ((pfx, ym), (n, id)) in maxes.OrderBy(x => x.Key))
            {
                var counter = seq.Counters.TryGetValue(pfx.ToString(), out var inner) && inner.TryGetValue(ym, out var v) ? v : 0;
                if (n > counter)
                    res.Add(new Diag(Severity.Error, "E_ID", "seq.yml", $"counters.{pfx}.{ym}", 0, $"通番 {counter} より大きい ID があります: {id}（seq.yml を {n} 以上に直すことを提案）"));
            }
        }

        // ---- 抜けの一覧（04 章 §4.5）----
        var testedFeatures = s.TestItems.Values.Where(t => t.Status == RecordStatus.Active).Select(t => t.Feature).ToHashSet();
        foreach (var f in s.Features.Values.Where(f => f.Status == RecordStatus.Active && !testedFeatures.Contains(f.Id)).OrderBy(f => f.Id, StringComparer.Ordinal))
            Add(Severity.Info, "I_NO_TEST", f.Id, "", $"検査事項がない機能です: {f.Id}");
        foreach (var t in s.TestItems.Values.Where(t => t.Status == RecordStatus.Active && t.ExistingTests.Count > 0 && t.Verifications.Count == 0).OrderBy(t => t.Id, StringComparer.Ordinal))
            Add(Severity.Info, "I_NOT_VERIFIED", t.Id, "", $"既存のテストはありますが、人が確かめた記録がありません: {t.Id}（自動のテスト結果は取り込み後に反映）");

        return res;
    }

    /// <summary>読み込みの診断と整合性の検査をまとめ、場所の注意・書き込みの残りも足して、並べて返す。</summary>
    public static List<Diag> Check(LedgerSnapshot s)
    {
        var all = new List<Diag>(s.Diags);
        all.AddRange(Validate(s));
        all.AddRange(LedgerStore.LocationWarnings(s.Dir));
        if (Directory.Exists(s.Dir)) all.AddRange(LedgerStore.Leftovers(s.Dir));
        return [.. all.OrderBy(d => d.Severity).ThenBy(d => d.File, StringComparer.Ordinal).ThenBy(d => d.Line).ThenBy(d => d.Path, StringComparer.Ordinal)];
    }
}
