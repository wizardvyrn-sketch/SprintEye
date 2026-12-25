using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;
using TraceLoop.Core.Verify;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace verify check</c>（FN-14、spec 04 §4.9、0.66A）: StateScope の定義の索引と実行の記録に照らし、変更ごとに流すシナリオと足りない確認を出す。
/// 台帳には書かない（読むだけ）。出力には関数名・確認点の名前が入る（端末だけ。ログには件数のみ）。
/// </summary>
static class VerifyCommand
{
    public sealed record Options(string? IndexFile, string? Source, string? Root, string? Runs, string? ChangesFile, IReadOnlyList<string> Functions,
        IReadOnlyList<string> Lines, string? At, string? Title, bool Json, string? AnalysisFile, string? Cr = null, bool Apply = false, bool PlanOnly = false,
        IReadOnlyList<string>? Harness = null, string? Diff = null, bool NoReanalyze = false);

    static readonly JsonSerializerOptions JsonOut = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>
    /// <c>trace verify index &lt;defs&gt; [--out file]</c>（0.79A）: StateScope の定義のフォルダから、StateScope なしで索引（statescope-index/1 の部分）を作る。
    /// --out が無ければ標準出力へ。入れなかったものは注意として標準エラーへ（黙って落とさない）。台帳は使わない。
    /// </summary>
    public static int Index(string defs, string? outFile, CmdCtx c)
    {
        DefsIndexResult r;
        try { r = DefsIndex.Build(Path.GetFullPath(defs, c.Cwd)); }
        catch (DefsIndexException e) { c.Err.WriteLine($"E_BAD_REQUEST: {e.Message}"); return TraceApp.Usage; }
        var json = r.Index.ToJsonString(JsonOut);
        if (outFile is null) c.Out.WriteLine(json);
        else
        {
            File.WriteAllText(Path.GetFullPath(outFile, c.Cwd), json + "\n");
            c.Out.WriteLine($"索引を書きました: 端末 {r.Terminals}・要素 {r.Elements}・状態 {r.States}・シナリオ {r.Scenarios} → {outFile}");
        }
        foreach (var n in r.Notes) c.Err.WriteLine($"注意: {n}");
        return 0;
    }

    public static int Check(string? ledgerFlag, Options o, CmdCtx c)
    {
        var sw = Stopwatch.StartNew();
        using var temp = new TempTree(c.Err);   // 0.86A: 古い版を取り出したフォルダ（終わりに消す）
        // ---- 解析の結果（台帳の索引、または --analysis の JSON）とソースの場所。索引・実行の記録・root は local.yml の verify.statescope でも書ける（0.67A）----
        string? currentLevel = null;   // 0.86A: 今の解析の入力の品質（解析し直した版と比べるため）
        IReadOnlyList<string>? exclude = null;   // 0.85A: root の exclude（Java・Kotlin を読むときに当てる）
        AnalysisGraph graph; string? sourceDir = o.Source is null ? null : Path.GetFullPath(o.Source, c.Cwd); string rootName;
        string? ledgerDir = null; LedgerSnapshot? ledgerSnap = null;
        string? indexFile = o.IndexFile is null ? null : Path.GetFullPath(o.IndexFile, c.Cwd);
        string? runsDir = o.Runs is null ? null : Path.GetFullPath(o.Runs, c.Cwd);
        var harness = Split(o.Harness ?? []);
        if (o.AnalysisFile is not null && (o.Cr is not null || o.Apply)) { c.Err.WriteLine("E_BAD_REQUEST: --cr・--apply は台帳と使います（--analysis とは使えません）"); return TraceApp.Usage; }
        if (o.Apply && o.Cr is null) { c.Err.WriteLine("E_BAD_REQUEST: --apply は --cr と使います（足りない確認をその変更要求の開発アイテムにする）"); return TraceApp.Usage; }
        if (o.AnalysisFile is not null)
        {
            var r = AnalysisResult.FromJson(File.ReadAllText(Path.GetFullPath(o.AnalysisFile, c.Cwd)));
            graph = new AnalysisGraph(r.Symbols, r.Entries, r.Calls, r.Data, r.Branches);
            rootName = r.Source.Root; currentLevel = r.Input.Level;
        }
        else
        {
            var (dir, code) = Commands.Open(ledgerFlag, c);
            if (dir is null) return code;
            var snap = LedgerStore.Load(dir);
            if (snap.Config is not { } cfg) { c.Err.WriteLine("E_LEDGER_INVALID: ledger.yml を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }
            ledgerDir = dir; ledgerSnap = snap;
            var vs = snap.Local?.StateScope;
            if (indexFile is null && vs?.Index is { } vi) indexFile = Path.GetFullPath(vi, dir);
            if (runsDir is null && vs?.Runs is { } vr) runsDir = Path.GetFullPath(vr, dir);
            var rootWanted = o.Root ?? vs?.Root;
            if (harness.Count == 0 && vs?.Harness is { Count: > 0 } vh) harness = [.. vh];
            var li = new LedgerIndex(dir);
            var root = rootWanted is not null ? cfg.Roots.FirstOrDefault(x => x.Name == rootWanted) : cfg.Roots.FirstOrDefault(x => li.GetAnalysisState(x.Name) is not null) ?? cfg.Roots.FirstOrDefault();
            if (root is null) { c.Err.WriteLine($"E_NOT_FOUND: root が見つかりません（{rootWanted}）"); return TraceApp.Usage; }
            if (li.LoadGraph(root.Name) is not { } g) { c.Err.WriteLine($"E_NOT_FOUND: root {root.Name} の解析結果がありません。先に `trace scan --reverse` を実行してください"); return TraceApp.CheckFailed; }
            graph = g; rootName = root.Name; exclude = root.Exclude; currentLevel = li.GetAnalysisState(root.Name)?.Level;
            sourceDir ??= snap.Local is { } l && l.Roots.TryGetValue(root.Name, out var lp) ? lp : root.Path is { } rp ? Path.GetFullPath(rp, dir) : null;
        }
        if (sourceDir is null || !Directory.Exists(sourceDir)) { c.Err.WriteLine($"E_NOT_FOUND: 対象のソースのフォルダがありません（--source で指定してください）: {sourceDir}"); return TraceApp.Usage; }
        if (o.NoReanalyze && o.Diff is null) { c.Err.WriteLine("E_BAD_REQUEST: --no-reanalyze は --diff と使います"); return TraceApp.Usage; }

        // ---- 0.86A [仮案-74]: 差分（--diff）。新しい側の版が作業ツリーと違えば、その版を取り出して解析し直し、そのソースで照らす ----
        List<DiffFile>? diffFiles = null; string? diffRev = null, diffEnd = null; Reanalysis? reanalysis = null; var kept = false;
        var modelDir = sourceDir;
        if (o.Diff is not null)
        {
            diffRev = o.Diff.Length == 0 ? null : o.Diff;
            if (VerifyDiff.Read(sourceDir, diffRev, out var err, out diffEnd) is not { } df) { c.Err.WriteLine($"E_BAD_REQUEST: 差分を読めません: {err}"); return TraceApp.Usage; }
            diffFiles = df;
            if (diffEnd is not null && df.Count > 0)
            {
                if (VerifyDiff.DiffersFromWorkTree(sourceDir, diffEnd) is not { } differs) { c.Err.WriteLine($"E_BAD_REQUEST: 版 {diffEnd} と作業ツリーを比べられません"); return TraceApp.Usage; }
                if (differs && o.NoReanalyze) kept = true;
                else if (differs)
                {
                    if (o.ChangesFile is not null || Split(o.Functions).Count > 0 || Split(o.Lines).Count > 0 || o.Cr is not null)
                    {
                        c.Err.WriteLine($"E_BAD_REQUEST: 差分の新しい側の版 {diffEnd} は作業ツリーと違うので、その版を解析し直して照らします。--cr・--fn・--line・--changes の変更は今のソースの変更なので、一緒には照らせません（別々に流すか、--no-reanalyze で今の解析を使う）");
                        return TraceApp.Usage;
                    }
                    var rsw = Stopwatch.StartNew();
                    var dest = temp.Create();
                    if (VerifyDiff.Extract(sourceDir, diffEnd, dest, out var xerr) is not { } extracted) { c.Err.WriteLine($"E_BAD_REQUEST: 版 {diffEnd} を取り出せません: {xerr}（--no-reanalyze で今の解析を使えます）"); return TraceApp.CheckFailed; }
                    AnalysisResult ar;
                    try { ar = CSharpAnalyzer.Analyze(rootName, dest, exclude ?? [], "none"); }
                    catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
                    {
                        c.Err.WriteLine($"E_BAD_REQUEST: 版 {diffEnd} を解析できません（{e.GetType().Name}: {e.Message}。--no-reanalyze で今の解析を使えます）"); return TraceApp.CheckFailed;
                    }
                    graph = new AnalysisGraph(ar.Symbols, ar.Entries, ar.Calls, ar.Data, ar.Branches);
                    modelDir = dest;
                    reanalysis = new Reanalysis(diffEnd, extracted, ar.Symbols.Count, ar.Input.Level, ar.Input.UnresolvedCalls, ar.Input.Calls, rsw.ElapsedMilliseconds, currentLevel);
                }
            }
        }

        // ---- 索引・ソース（読むだけ）・実行の記録 ----
        if (indexFile is null) { c.Err.WriteLine("E_BAD_REQUEST: 定義の索引を --index で指定するか、local.yml の verify.statescope.index に書いてください"); return TraceApp.Usage; }
        JsonNode index; VerifyModel model;
        try
        {
            index = VerifyLoader.ReadIndex(indexFile);
            model = VerifyLoader.Build(index, graph, VerifyLoader.LoadSource(modelDir, graph, exclude), harness);
        }
        catch (VerifySetupException e) { c.Err.WriteLine($"{(e.Problem == VerifySetupProblem.IndexMissing ? "E_NOT_FOUND" : "E_BAD_REQUEST")}: {e.Message}"); return TraceApp.Usage; }
        if (index["tool"]?.GetValue<string>() == DefsIndex.Tool && !o.Json)
        {
            // 0.79A: 定義のフォルダから作った索引（StateScope の export ではない）。入れなかったものも出す
            c.Out.WriteLine($"定義のフォルダから索引を作りました（制約・一致・出来事・ダイアログの扱い・探索は入れていません）: {indexFile}");
            foreach (var n in index["notes"]?.AsArray() ?? []) c.Out.WriteLine($"  注意: {n}");
        }
        var runs = runsDir is null ? new Dictionary<string, RunSummary>() : VerifyEngine.ReadRuns(VerifyLoader.LoadRuns(runsDir));

        // ---- 変更 ----
        var changes = new List<VerifyChange>();
        if (o.ChangesFile is not null)
        {
            JsonArray list;
            try { list = JsonNode.Parse(File.ReadAllText(Path.GetFullPath(o.ChangesFile, c.Cwd))) as JsonArray ?? throw new JsonException("配列ではありません"); }
            catch (Exception e) when (e is JsonException or IOException) { c.Err.WriteLine($"E_BAD_REQUEST: 変更の一覧を読めません（[{{key, title, units, lines, at}}] の JSON）: {e.Message}"); return TraceApp.Usage; }
            foreach (var ch in list)
                changes.Add(new VerifyChange(ch?["key"]?.GetValue<string>() ?? $"change{changes.Count + 1}", ch?["title"]?.GetValue<string>() ?? "",
                    (ch?["units"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToList(), (ch?["lines"] as JsonArray ?? []).Select(x => x!.GetValue<string>()).ToList(),
                    ch?["at"]?.GetValue<string>() ?? o.At, ch?["fuzzy"]?.GetValue<bool>() ?? false));
        }
        var fns = Split(o.Functions); var lines = Split(o.Lines);
        if (fns.Count > 0 || lines.Count > 0)
        {
            // --fn: 部品の名前（型.メンバー、Main:MapPost /api/…）の完全一致か、部品の ID（ファイル|名前）
            var ids = fns.SelectMany(f => model.Units.Concat(model.OtherUnits).Where(u => u.Id == f || u.Name == f).Select(u => u.Id)).Distinct().ToList();
            var unknown = fns.Where(f => !model.Units.Concat(model.OtherUnits).Any(u => u.Id == f || u.Name == f)).ToList();
            if (unknown.Count > 0) c.Err.WriteLine($"注意: 部品が見つからない名前: {string.Join(", ", unknown)}（`型.メンバー` の形か `ファイル|名前`）");
            changes.Add(new VerifyChange("change", o.Title ?? "", [.. ids, .. unknown], lines, o.At));   // 0.90A: 見つからない名前も渡す（「流すシナリオなし」でなく「判断できない」にする）
        }
        ChangeRequest? cr = null;
        if (o.Cr is not null)
        {
            if (!ledgerSnap!.ChangeRequests.TryGetValue(o.Cr, out cr)) { c.Err.WriteLine($"E_NOT_FOUND: 変更要求が台帳にありません: {o.Cr}"); return TraceApp.Usage; }
            var ch = VerifyCr.ChangeFrom(cr, rootName);
            if (ch.Units.Count == 0) { c.Err.WriteLine($"E_BAD_REQUEST: {cr.Id} に「対象」に振り分けた関数がありません（`trace impact --cr {cr.Id}` → `trace screen {cr.Id} --decision 対象`）"); return TraceApp.Usage; }
            changes.Add(ch with { At = o.At ?? ch.At });
        }
        // 0.70A: --diff [版]: git の差分の行を 1 つの変更にする（読むだけ）。版が無ければ作業中の変更（HEAD と作業ツリー、管理の外の新しいファイル）
        DiffSummary? diff = null;
        if (diffFiles is { } files)
        {
            var rev = diffRev; var endRev = diffEnd;
            var info = endRev is null ? null : VerifyDiff.CommitInfo(sourceDir, endRev);
            var at = o.At ?? info?.Date ?? (endRev is null ? c.Clock.GetLocalNow().ToString("yyyy-MM-dd") : null);
            var title = o.Title ?? (rev is not null && rev.EndsWith("^!", StringComparison.Ordinal) && info is { } ci ? ci.Subject : "");
            var ch = VerifyDiff.ToChange(rev ?? "作業中の変更", title, at, files);
            var hit = files.Where(f => !f.Deleted && VerifyDiff.Positions(f).Any(l => VerifyEngine.AnyUnitAt(model, f.Path, l) is not null)).Select(f => f.Path).ToList();
            // 0.82A: 部品に当てたファイルの中で、どの部品にも当たらない行（列挙型・コンストラクタの無い型の欄・型の外）。黙って落とさず出す
            var unmatched = files.Where(f => !f.Deleted && hit.Contains(f.Path))
                .SelectMany(f => f.Lines.Where(l => VerifyEngine.UnitAt(model.Units, model.Lines, f.Path, l) is null
                    && !(model.Lines.TryGetValue(f.Path, out var tx) && l >= 1 && l <= tx.Length && (VerifyEngine.Neutral(tx[l - 1]) || VerifyEngine.CsHeader(tx[l - 1])))).Select(l => $"{f.Path}:{l}")).ToList();   // 空行・注釈・using・namespace は出さない
            // 0.82A: ファイルの残り（ts の module）の空行・注釈・import の行は、変更として数えない（照合の本体と同じ判定）。件数を出す
            var inert = files.Where(f => !f.Deleted).SelectMany(f => f.Lines.Where(l => VerifyEngine.UnitAt(model.Units, model.Lines, f.Path, l) is { } u
                && model.Lines.TryGetValue(f.Path, out var tx) && l >= 1 && l <= tx.Length && VerifyEngine.InertTopLine(u, tx[l - 1]))).Count();
            var outside = files.Where(f => !f.Deleted && !hit.Contains(f.Path)).Select(f => f.Path).Order(StringComparer.Ordinal).ToList();
            var shifted = endRev is null || reanalysis is not null ? [] : VerifyDiff.ChangedSince(sourceDir, endRev, hit);   // 0.86A: 解析し直したなら行はその版のファイルに当てている
            diff = new DiffSummary(ch.Key, files.Count, hit.Count, outside, files.Where(f => f.Deleted).Select(f => f.Path).Order(StringComparer.Ordinal).ToList(),
                files.Count(f => f.Untracked), shifted, files.Count(f => f.Trivial == TrivialKind.VersionOnly), files.Count(f => f.Trivial == TrivialKind.WhitespaceOnly), unmatched, inert, reanalysis, kept);
            if (files.Count > 0) changes.Add(ch);
            else if (changes.Count == 0) { c.Out.WriteLine($"差分がありません（{ch.Key}）"); return TraceApp.Ok; }
        }
        if (changes.Count == 0) { c.Err.WriteLine("E_BAD_REQUEST: 変更を --cr（変更要求）・--diff（git の差分）・--fn（部品の名前）・--line（ファイル:行）・--changes（JSON）のどれかで指定してください"); return TraceApp.Usage; }
        var results = changes.Select(ch => VerifyEngine.Assess(model, ch, runs)).ToList();

        // ---- 出力 ----
        var s = model.Stats;
        if (o.PlanOnly)
        {
            // trace verify plan: 流すシナリオだけ（変更ごとの和。StateScope にそのまま貼れる形）
            var plan = results.SelectMany(r => r.Advised).Distinct(StringComparer.Ordinal).ToList();
            foreach (var f in results.SelectMany(r => r.Findings).Where(f => f.Kind == VerifyEngine.UndecidedKind).Select(f => f.Detail).Distinct())
                c.Err.WriteLine($"注意: 判断できない変更があるので、全シナリオを出します — {f}");
            c.Out.WriteLine(VerifyLoader.RunCommand(plan) ?? "流すシナリオはありません（`trace verify check` で理由を見る）");
            if (diff?.Reanalyzed is { } pr) foreach (var l in ReanalysisLines(pr)) c.Err.WriteLine(l.TrimStart());
            if (diff is { Shifted.Count: > 0 }) c.Err.WriteLine($"注意: {ShiftedNote(diff)}");
            c.Log.Write(new VerifyCheckEvent(LogRootName.From(rootName), s.Points, s.PointsLinked, model.Scenarios.Count, changes.Count, plan.Count, results.Sum(r => r.Findings.Count), sw.ElapsedMilliseconds, LogOutcome.Ok, diff?.Files, reanalysis?.Symbols));
            return TraceApp.Ok;
        }
        List<(string Id, VerifyItemProposal P)> added = [];
        if (o.Apply && cr is not null)
        {
            var proposals = VerifyCr.ItemsFor(results.Single(r => r.Key == cr.Id), cr.Items);
            var session = c.Session(ledgerDir!);
            foreach (var p in proposals)
            {
                try { added.Add((ItemOps.Add(session, cr.Id, p.Summary, p.Kind).Id, p)); }
                catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return e is LedgerRequestException ? TraceApp.Usage : TraceApp.WriteFailed; }
            }
        }
        if (o.Json)
            c.Out.WriteLine(JsonSerializer.Serialize(new { stats = s, scenarios = model.Scenarios.Count, runs = runs.Count, diff, results, added = added.Select(x => new { id = x.Id, kind = Jp.Name(x.P.Kind), summary = x.P.Summary }) }, JsonOut));
        else
        {
            c.Out.WriteLine($"照合 root {rootName}: 部品 {s.Units}・辺 {s.Edges}（プロセスをまたぐ経路・メッセージ {s.CrossKindsCount}）・要素 {s.ElementsLinked}/{s.Elements}（確実 {s.ElementsSure}）・出来事 {s.EventsLinked}/{s.Events}・確認点 {s.PointsLinked}/{s.Points}・シナリオ {model.Scenarios.Count}・実行の記録 {runs.Count} シナリオ分");
            // 0.84A: 単体テストの届き方（C# の部品だけ）。テストが無ければ見ないことを言う（黙って外さない）
            c.Out.WriteLine(model.Tests.Roots == 0 ? "  単体テスト: 見つからない（テストの属性 [Fact] などが無い）ので、届き方は見ません"
                : $"  単体テスト {model.Tests.Roots} 本（C# の部品のうち届く {model.Tests.Reached.Count(u => !model.Tests.Side.Contains(u))}・テストの側 {model.Tests.Side.Count}。TypeScript の部品は見ない）");
            if (s.Unlinked.Count > 0) c.Out.WriteLine($"  結び付かない要素: {string.Join(", ", s.Unlinked.Take(12))}{(s.Unlinked.Count > 12 ? " ほか" : "")}");
            foreach (var r in results)
            {
                c.Out.WriteLine();
                c.Out.WriteLine($"■ {r.Key}{(r.Title.Length > 0 ? " — " + r.Title : "")}");
                if (diff is not null && r.Key == diff.Key)
                {
                    c.Out.WriteLine($"  差分: ファイル {diff.Files}（部品に当てた {diff.Matched}{(diff.Untracked > 0 ? $"・管理の外の新しいファイル {diff.Untracked}" : "")}）");
                    if (diff.Reanalyzed is { } ra) foreach (var l in ReanalysisLines(ra)) c.Out.WriteLine(l);
                    if (diff.KeptAnalysis) c.Out.WriteLine("  今の解析で照らしました（--no-reanalyze。新しい側の版は作業ツリーと違います）");
                    if (diff.Outside.Count > 0) c.Out.WriteLine($"  部品の無いファイル（照合の外）: {string.Join(", ", diff.Outside.Take(8))}{(diff.Outside.Count > 8 ? $" ほか {diff.Outside.Count - 8}" : "")}");
                    if (diff.InertLines > 0) c.Out.WriteLine($"  数えない行（画面のファイルの残りの空行・注釈・import）: {diff.InertLines} 行");
                    if (diff.UnmatchedLines.Count > 0) c.Out.WriteLine($"  部品に当たらない行（照合の外。列挙型・コンストラクタの無い型の欄など）: {diff.UnmatchedLines.Count} 行（{string.Join(", ", diff.UnmatchedLines.Take(8))}{(diff.UnmatchedLines.Count > 8 ? " ほか" : "")}）");
                    if (diff.Deleted.Count > 0) c.Out.WriteLine($"  消したファイル（照合の外。呼び出し元の変更で見る）: {string.Join(", ", diff.Deleted.Take(8))}{(diff.Deleted.Count > 8 ? " ほか" : "")}");
                    if (diff.VersionOnly + diff.WhitespaceOnly > 0) c.Out.WriteLine($"  中身の無い変更の候補: 版番号の更新だけ {diff.VersionOnly}・空白だけ {diff.WhitespaceOnly}（照合には数えたままです。対象外にするかは人が決めます）");
                    if (diff.Shifted.Count > 0) c.Out.WriteLine($"  注意: {ShiftedNote(diff)}");
                }
                c.Out.WriteLine($"  変えた部品: {(r.Units.Count > 0 ? string.Join(", ", VerifyLoader.UnitNames(r.Units)) : "（見つからない）")}／影響する部品 {r.AffectedUnits}・確認点 {r.AffectedPoints.Count}（直接 {r.DirectPoints.Count}）");
                c.Out.WriteLine($"  流す: {(r.Plan.Count > 0 ? string.Join(" ", r.Plan) : "なし")}");
                if (r.Fallback is { } fb) c.Out.WriteLine($"  判断できない変更があるので、全シナリオ（{fb.Count} 本）を勧めます: {string.Join(" ", fb)}");
                if (r.ManualOnly is { Count: > 0 } mo) c.Out.WriteLine($"  手で流す候補（定義で skip）: {string.Join(" ", mo)}");
                if (r.RunsButNotObserve.Count > 0) c.Out.WriteLine($"  実行はするが影響を見ない: {string.Join(" ", r.RunsButNotObserve)}");
                if (r.Fallback is null) c.Out.WriteLine($"  流さなくてよい: {r.Excess.Count} 本");
                foreach (var f in r.Findings) c.Out.WriteLine($"  - {f.Kind}: {((f.Point ?? f.Scenario) is { } at ? at + " " : "")}{f.Detail}");
                if (r.Findings.Count == 0) c.Out.WriteLine("  指摘なし");
            }
            if (o.Apply && cr is not null)
            {
                c.Out.WriteLine();
                c.Out.WriteLine(added.Count > 0 ? $"開発アイテムを足しました（{cr.Id}）:" : $"足す開発アイテムはありません（{cr.Id}。同じ要約のアイテムは足さない）");
                foreach (var (id, p) in added) c.Out.WriteLine($"  {id} [{Jp.Name(p.Kind)}] {p.Summary}（{p.Reason}）");
            }
            else if (cr is not null && VerifyCr.ItemsFor(results.Single(r => r.Key == cr.Id), cr.Items) is { Count: > 0 } props)
                c.Out.WriteLine($"\n  足りない確認を開発アイテムにするには `trace verify check --cr {cr.Id} --apply`（{props.Count} 件: {string.Join("・", props.GroupBy(p => Jp.Name(p.Kind)).Select(g => $"{g.Key} {g.Count()}"))}）");
            c.Out.WriteLine();
            c.Out.WriteLine("※ 照合は下書きです（名前の文字列での静的な結び付き。推定は推定）。流すシナリオは `statescope run <defs> --scenario a,b` に貼れます");
        }
        c.Log.Write(new VerifyCheckEvent(LogRootName.From(rootName), s.Points, s.PointsLinked, model.Scenarios.Count, changes.Count,
            results.Sum(r => r.Advised.Count), results.Sum(r => r.Findings.Count), sw.ElapsedMilliseconds, LogOutcome.Ok, diff?.Files, reanalysis?.Symbols));
        return TraceApp.Ok;
    }

    /// <summary>--diff の要約（端末と JSON だけ。ログにはファイルの数だけ）。</summary>
    /// <param name="Shifted">差分の新しい側の版の後にまた変わったファイル（行を今のファイルに当てるので、ずれうる）。</param>
    /// <param name="Reanalyzed">0.86A: 新しい側の版を取り出して解析し直したとき、その要約。</param>
    /// <param name="KeptAnalysis">0.86A: 新しい側の版は作業ツリーと違うが、--no-reanalyze で今の解析を使った。</param>
    sealed record DiffSummary(string Key, int Files, int Matched, IReadOnlyList<string> Outside, IReadOnlyList<string> Deleted, int Untracked, IReadOnlyList<string> Shifted, int VersionOnly,
        int WhitespaceOnly, IReadOnlyList<string> UnmatchedLines, int InertLines, Reanalysis? Reanalyzed = null, bool KeptAnalysis = false);

    /// <summary>0.86A [仮案-74]: 解析し直した版の要約（端末と JSON。ログには記号の数だけ）。</summary>
    sealed record Reanalysis(string Rev, int Files, int Symbols, string Level, int Unresolved, int Calls, long Ms, string? CurrentLevel);

    static IEnumerable<string> ReanalysisLines(Reanalysis r)
    {
        yield return $"  解析し直した版: {r.Rev}（取り出したファイル {r.Files}・記号 {r.Symbols}・入力の品質 {r.Level}{(r.CurrentLevel is { } cl ? $"（今の解析は {cl}）" : "")}・{r.Ms} ms。行と部品はその版のもの。今の解析と台帳は変えていません）";
        if (r.Level != AnalysisResult.Good)
            yield return $"  警告: その版の解析の入力の品質が「{r.Level}」です（未解決の呼び出し {r.Unresolved}/{r.Calls}）。取りこぼしが出ることがあります";
    }

    static string ShiftedNote(DiffSummary d) =>
        $"{string.Join(", ", d.Shifted.Take(6))}{(d.Shifted.Count > 6 ? " ほか" : "")} はその版の後にも変わっています（--no-reanalyze なので行は今のファイルに当てています。ずれることがあります）";

    /// <summary>0.86A: 取り出した版のフォルダ。終わりに消す（git のオブジェクトではないが、読み取り専用のファイルがあっても消せるように属性を戻す）。</summary>
    sealed class TempTree(TextWriter err) : IDisposable
    {
        public string? Dir { get; private set; }
        public string Create() => Dir = Directory.CreateTempSubdirectory("traceloop-rev-").FullName;
        public void Dispose()
        {
            if (Dir is null || !Directory.Exists(Dir)) return;
            try
            {
                foreach (var f in Directory.EnumerateFiles(Dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(Dir, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { err.WriteLine($"注意: 一時のフォルダを消せませんでした: {Dir}（{e.Message}）"); }
        }
    }

    static List<string> Split(IEnumerable<string> xs) => xs.SelectMany(x => x.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
}
