using TraceLoop.Core.Impact;
using TraceLoop.Core.Import;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

/// <summary>
/// 台帳の操作を、乱数で選んだ順・引数で大量に流す（バグ分析 2026-11-14 の対策の試行。docs/review/bug-analysis-2026-11-14.md）。
/// 個別のテストは「書いた人が思いついた順」しか通らない。これまでに逃した不具合は「やり直し」「2 回目」「別の操作のあと」に集中していたので、順序を機械に選ばせる。
/// 不変条件: ①操作の結果は「成功」か「利用者に理由を返す拒否（<see cref="LedgerRequestException"/>）」だけ。
/// <see cref="LedgerInvalidException"/>（操作が検査に通らない状態を作ろうとした = 実装の抜け）や、その他の例外は不具合。
/// ②成功のあと、台帳は検査エラー 0 で、読み直せる。③読み取り専用の導出（点検・未了の一覧・保守資料）が落ちない。
/// 種（seed）を固定しているので、失敗は再現できる。長く回すときは環境変数 TRACELOOP_WALK=&lt;種の数&gt;。
/// </summary>
public class OpsRandomWalkTests
{
    sealed record Failure(int Seed, int Step, string Op, string Error);

    static string NewLedger()
    {
        var dir = TmpCopy.Ledger("traceloop-walk-");
        var s = new LedgerSession(dir, userName: () => "walker");
        // 取り込みの記録（import_key つき）も混ぜる。サンプルの root 名を台帳に合わせる
        var text = File.ReadAllText(Path.Combine(TestSupport.RepoRoot(), "samples", "import", "example-import.yml")).Replace("root: \"mini\"", "root: \"app\"");
        var d = new List<Diag>();
        ImportOps.Apply(s, ImportPackageReader.Read(YamlCodec.Parse(text), "walk.yml", d)!, "walk.yml");
        new LedgerIndex(dir).StoreAnalysis(MiniAnalysis.Value, DateTimeOffset.Now, 1);   // 0.80A: 洗い出し・振り分けの歩に使う
        return dir;
    }

    static T Pick<T>(Random r, IReadOnlyList<T> xs) => xs[r.Next(xs.Count)];

    /// <summary>1 歩。いまの台帳から実在する ID を選び（ときどき、実在しない ID・空の理由も混ぜる）、操作を 1 つ実行する。戻り値は操作の説明。</summary>
    static string Step(Random r, LedgerSession s, LedgerSnapshot snap, Action<Action> run)
    {
        var qs = snap.Discussions.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var crs = snap.ChangeRequests.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        var items = snap.ChangeRequests.Values.SelectMany(c => c.Items).Select(i => i.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var fs = snap.Features.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        string Q() => r.Next(25) == 0 ? "Q9999_001" : Pick(r, qs);
        string C() => r.Next(25) == 0 ? "C9999_001" : Pick(r, crs);
        string I() => items.Count == 0 || r.Next(25) == 0 ? "C9999_001-01" : Pick(r, items);
        string F() => r.Next(25) == 0 ? "F9999_001" : Pick(r, fs);
        string? Why() => r.Next(6) == 0 ? null : "理由" + r.Next(100);
        string AltOf(string q) => snap.Discussions.TryGetValue(q, out var d) && d.Alternatives.Count > 0 && r.Next(10) != 0 ? Pick(r, d.Alternatives).Id[^1..] : "A";

        string q = Q(), q2 = Q(), c = C(), i = I(), f = F();
        switch (r.Next(36))
        {
            case 0: run(() => QaOps.Decide(s, q, AltOf(q), null, null, null)); return $"decide {q}";
            case 1: run(() => QaOps.Answer(s, q, r.Next(8) == 0 ? " " : "回答", null, null)); return $"answer {q}";
            case 2: run(() => QaOps.Proceed(s, q, Why())); return $"proceed {q}";
            case 3: run(() => QaOps.Defer(s, q, Why() ?? "", r.Next(2) == 0 ? null : "2026-12-01")); return $"defer {q}";
            case 4: run(() => QaOps.Withdraw(s, q, Why() ?? "")); return $"withdraw {q}";
            case 5: run(() => QaOps.Reopen(s, q, Why() ?? "")); return $"reopen {q}";
            case 6: run(() => QaOps.AddAlternative(s, q, "案" + r.Next(100), null, null)); return $"alt-add {q}";
            case 7: { var to = r.Next(3) == 0 ? f : q2; var k = r.Next(2) == 0 ? RelatedKind.Related : RelatedKind.NotRelated; run(() => QaOps.Relate(s, q, to, k, null)); return $"relate {q} {to}"; }
            case 8: { var k = r.Next(2) == 0 ? RelatedKind.ResolvedBy : RelatedKind.Duplicate; run(() => QaOps.ResolveBy(s, q, q2, k, null)); return $"resolve-by {q} {q2}"; }
            case 9: run(() => QaOps.Add(s, "新しい協議" + r.Next(100), null, r.Next(3) == 0 ? q : null, r.Next(2) == 0 ? [f] : null)); return $"qa add (parent {q})";
            case 10: run(() => QaOps.Reflect(s, q, r.Next(3) == 0 ? c : null, null)); return $"reflect {q}";
            case 11: run(() => QaOps.Link(s, c, q)); return $"link {c} {q}";
            case 12: run(() => QaOps.Wait(s, i, q)); return $"wait {i} {q}";
            case 13: run(() => QaOps.Release(s, r.Next(2) == 0 ? i : null, r.Next(2) == 0 ? q : null)); return $"release {i}/{q}";
            case 14: run(() => ItemOps.Add(s, c, "アイテム" + r.Next(100), Pick(r, Enum.GetValues<ItemKind>()), r.Next(2) == 0 ? f : null, Pick(r, Enum.GetValues<ItemStatus>()))); return $"item add {c}";
            case 15:
            case 16: { var st = Pick(r, Enum.GetValues<ItemStatus>()); run(() => ItemOps.SetStatus(s, i, st, Why())); return $"item status {i} {st}"; }
            case 17: run(() => ItemOps.ReconfirmDecision(s, i)); return $"reconfirm {i}";
            case 18: { var st = Pick(r, Enum.GetValues<CrStatus>()); run(() => ItemOps.SetCrStatus(s, c, st, Why())); return $"cr status {c} {st}"; }
            case 19: run(() => CrOps.Verify(s, i, Pick(r, Enum.GetValues<VerifyMethod>()), null)); return $"verify {i}";
            case 20: run(() => CrOps.Close(s, c, false, null, null)); return $"close {c}";
            case 21: { var to = r.Next(2) == 0 ? C() : "バックログ" + r.Next(100); run(() => CrOps.Close(s, c, false, null, to)); return $"close {c} carry {to}"; }
            case 22: run(() => CrOps.Close(s, c, true, Why(), null)); return $"close {c} force";
            case 23: run(() => CrOps.Cancel(s, c, Why())); return $"cancel {c}";
            case 24: run(() => LedgerOps.RegisterChangeRequest(s, "変更要求" + r.Next(100), null, r.Next(2) == 0 ? f : null)); return "cr new";
            case 25: run(() => FeatureOps.Rename(s, f, "機能" + r.Next(100))); return $"rename {f}";
            case 28: run(() => CrOps.Reopen(s, c, Why())); return $"reopen {c}";
            case 29: run(() => ItemBulk.VerifyMany(s, r.Next(2) == 0 ? [i] : [], Pick(r, Enum.GetValues<VerifyMethod>()), null)); return $"bulk verify {i}";
            case 30: { var st = Pick(r, Enum.GetValues<ItemStatus>()); run(() => ItemBulk.SetStatusMany(s, [i], st, Why())); return $"bulk status {i} {st}"; }
            case 27:
            {
                string P() => r.Next(8) == 0 ? "/abs/x.cs" : r.Next(2) == 0 ? $"src/D{r.Next(4)}/" : $"src/D{r.Next(4)}/F{r.Next(3)}.cs";
                var edit = new ScopeEdit(r.Next(2) == 0 ? [P()] : [], r.Next(3) == 0 ? [P()] : [], r.Next(4) == 0 ? [P()] : []);
                run(() => FeatureScopeOps.Set(s, f, edit, "app", null)); return $"scope {f}";
            }
            case 31: run(() => Refuse(() => ImpactRunner.RunForCr(s.Dir, c, s))); return $"impact rerun {c}";
            case 34:
            {
                // 0.81A: 画面で組み立てた起点で洗い出す（語・機能・関数・空・1 文字を混ぜる）
                var pool = new List<StartSpec> { new(StartKind.Keyword, null, "memo", null), new(StartKind.Keyword, null, "search", null), new(StartKind.Keyword, null, "m", null),
                    new(StartKind.Feature, f, null, null), new(StartKind.Function, null, null, new Anchor { Root = "", File = "", Kind = AnchorKind.Function, Symbol = "M:MiniApp.Core.MemoService.Add(System.String)" }) };
                var given = Enumerable.Range(0, r.Next(3)).Select(_ => Pick(r, pool)).ToList();
                run(() => Refuse(() => ImpactRunner.RunForCr(s.Dir, c, s, starts: given))); return $"impact starts {c} x{given.Count}";
            }
            case 35:
            {
                // 0.81A: 決定を未決に戻す（決めた候補・未決の候補・附番済みを混ぜる）
                var cands = snap.ChangeRequests.TryGetValue(c, out var cr2) && cr2.AnalysisRuns.Count > 0 ? new LedgerIndex(s.Dir).LoadCandidates(c, cr2.AnalysisRuns.Max(x => x.Run)) : [];
                if (cands.Count == 0) { run(() => ImpactOps.Unscreen(s, c, 1, [])); return $"undo {c} (none)"; }
                var pick = Enumerable.Range(0, 1 + r.Next(2)).Select(_ => Pick(r, cands)).ToList();
                run(() => ImpactOps.Unscreen(s, c, cands[0].Run, [.. pick.Select(x => new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash })]));
                return $"undo {c} x{pick.Count}";
            }
            case 32: run(() => Refuse(() => ImpactWithKeyword(s, c, r.Next(6) == 0 ? "zzz" : "memo"))); return $"impact -k {c}";
            case 33:
            {
                var cands = snap.ChangeRequests.TryGetValue(c, out var cr) && cr.AnalysisRuns.Count > 0 ? new LedgerIndex(s.Dir).LoadCandidates(c, cr.AnalysisRuns.Max(x => x.Run)) : [];
                if (cands.Count == 0) { run(() => ImpactOps.Screen(s, c, 1, [])); return $"screen {c} (none)"; }
                var pick = Enumerable.Range(0, 1 + r.Next(3)).Select(_ => Pick(r, cands)).DistinctBy(x => x.Rank).ToList();
                var dec = Pick(r, Enum.GetValues<Decision>());
                var reqs = pick.Select(x => new ImpactOps.ScreenRequest(new Anchor { Root = x.Root, File = x.File, Kind = AnchorKind.Function, Symbol = x.Symbol, Hash = x.Hash },
                    x.Dist < 0 ? null : x.Dist, x.Why, dec, Why(), r.Next(2) == 0 ? null : "要約", Pick(r, Enum.GetValues<ItemKind>()))).ToList();
                run(() => ImpactOps.Screen(s, c, cands[0].Run, reqs)); return $"screen {c} {dec} x{reqs.Count}";
            }
            default: run(() => QaOps.Decide(s, q, AltOf(q), "人", "2026-11-14", "メモ")); return $"decide(by) {q}";
        }
    }

    /// <summary>洗い出しを始められない理由（<see cref="ImpactRunException"/>）は、利用者に理由を返す拒否として扱う。</summary>
    static void Refuse(Action act)
    {
        try { act(); }
        catch (ImpactRunException e) { throw new LedgerRequestException(e.Message); }
    }

    /// <summary><c>trace impact --cr &lt;C&gt; -k &lt;語&gt;</c> と同じ道（起点の解決 → 順位づけ → 記録）。</summary>
    static void ImpactWithKeyword(LedgerSession s, string cr, string word)
    {
        var index = new LedgerIndex(s.Dir);
        var graph = index.LoadGraph("app")!;
        var start = ImpactRunner.ResolveStarts(LedgerStore.Load(s.Dir), graph, new ImpactStart([word], [], []), [], cr, out _);
        var res = ImpactEngine.Rank(graph, start);
        if (res.AllStarts == 0) throw new ImpactRunException(ImpactRunException.NotFound, "起点に合う関数がありません", noMatch: true);
        ImpactRunner.Record(s, index, cr, index.GetAnalysisState("app")!, graph, start, res, "app", [], null, new ImpactRunOptions(NoCochange: true), DateTimeOffset.Now);
    }

    static readonly Lazy<TraceLoop.Core.Analysis.AnalysisResult> MiniAnalysis = new(() =>
        TraceLoop.Analyzers.CSharp.CSharpAnalyzer.Analyze("app", Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1"), []));

    static List<Failure> Walk(int seed, int steps)
    {
        var fails = new List<Failure>();
        var dir = NewLedger();
        try
        {
            var s = new LedgerSession(dir, userName: () => "walker");
            var r = new Random(seed);
            for (var n = 0; n < steps && fails.Count < 3; n++)
            {
                var snap = LedgerStore.Load(dir);
                string? error = null; var ok = false;
                var op = Step(r, s, snap, act =>
                {
                    try { act(); ok = true; }
                    catch (LedgerRequestException) { /* 理由を返す拒否は正しい結果 */ }
                    catch (Exception e) { error = $"{e.GetType().Name}: {e.Message}"; }
                });
                if (error is not null) { fails.Add(new Failure(seed, n, op, error)); continue; }
                if (!ok) continue;
                try
                {
                    var after = LedgerStore.Load(dir);
                    var bad = LedgerValidator.Check(after).Where(x => x.Severity == Severity.Error).ToList();
                    if (bad.Count > 0) { fails.Add(new Failure(seed, n, op, "検査エラー: " + bad[0])); continue; }
                    if (n % 8 == 0)
                    {
                        LedgerSweep.Run(after, new DateOnly(2026, 11, 14));
                        BacklogView.Compute(after);
                        var doc = MaintenanceReport.Build(after, DateTimeOffset.Now, "walk");
                        doc.ToHtml(); doc.ToMarkdown();
                        foreach (var c in after.ChangeRequests.Values) CrOps.Evaluate(after, c);
                        foreach (var q in after.Discussions.Keys) LedgerRipple.For(after, q, null);
                    }
                }
                catch (Exception e) { fails.Add(new Failure(seed, n, op, $"導出で例外 {e.GetType().Name}: {e.Message}")); }
            }
        }
        finally { TmpCopy.Rm(dir); }
        return fails;
    }

    [Fact]
    public void Random_operation_sequences_only_succeed_or_refuse_with_a_reason_and_keep_the_ledger_valid()
    {
        var seeds = int.TryParse(Environment.GetEnvironmentVariable("TRACELOOP_WALK"), out var n) && n > 0 ? n : 6;
        var fails = Enumerable.Range(1, seeds).AsParallel().WithDegreeOfParallelism(4).SelectMany(seed => Walk(seed, 150)).OrderBy(f => f.Seed).ThenBy(f => f.Step).ToList();
        Assert.True(fails.Count == 0, $"{fails.Count} 件（種 {seeds}）:\n" + string.Join("\n", fails.Take(12).Select(f => $"seed {f.Seed} step {f.Step}: {f.Op} → {f.Error}")));
    }
}
