using System.Diagnostics;
using TraceLoop.Bridge;
using TraceLoop.Core.Import;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>
/// <c>trace qa</c>: 協議（Q&amp;A 表）の取り込み（import）・未決一覧（list）・採用案の決定（decide）・変更要求への紐づけ（link）・開発アイテムの協議待ち（wait）（spec 04 §4.4）。
/// 元の表は読むだけ。出力には質問の見出しが入る（端末だけ。ログには件数のみ）。
/// </summary>
static class QaCommand
{
    /// <summary>取り込み設定: 存在するファイルのパスならそれ、そうでなければ台帳の <c>profiles/&lt;名前&gt;.yml</c>。</summary>
    static QaProfile LoadProfile(string spec, string ledgerDir, string cwd)
    {
        var asPath = Path.GetFullPath(spec, cwd);
        string path, name;
        if (File.Exists(asPath)) { path = asPath; name = Path.GetFileNameWithoutExtension(asPath); }
        else
        {
            path = Path.Combine(ledgerDir, "profiles", spec + ".yml");
            name = spec;
            if (!File.Exists(path)) throw new QaImportException($"取り込み設定が見つかりません: {spec}（ファイルのパスか、台帳の profiles/{spec}.yml）");
        }
        return QaProfile.Parse(name, File.ReadAllText(path));
    }

    // ---- trace qa import ----
    public static int Import(string? ledgerFlag, string file, string profileSpec, bool dryRun, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var sw = Stopwatch.StartNew();
        var full = Path.GetFullPath(file, c.Cwd);
        var fileName = Path.GetFileName(full);
        try
        {
            var profile = LoadProfile(profileSpec, dir, c.Cwd);
            var tables = QaTableReader.Read(full, profile.Encoding);
            var kind = QaTableReader.IsCsv(full) ? QSourceKind.Csv : QSourceKind.Excel;
            QaImportResult res;
            if (dryRun)
            {
                var snap = LedgerStore.Load(dir);
                res = QaImporter.Plan(snap, profile, tables, fileName, kind, new OpContext("dryrun0", "dry-run", c.Clock.GetLocalNow()));
            }
            else res = QaOps.Import(c.Session(dir), profile, tables, fileName, kind);
            c.Out.WriteLine($"{(dryRun ? "取り込みの予行（何も書いていません）" : "取り込みました")}: {fileName}（設定 {profile.Name}、シート {tables.Count}）");
            c.Out.WriteLine($"  協議事項 作成 {res.Created.Count}（うち案 {res.Created.Sum(q => q.Alternatives.Count)}）・更新 {res.Updated.Count}・変更なし {res.Skipped}・警告 {res.Warnings.Count}");
            var byStatus = res.Created.GroupBy(q => q.Status).OrderBy(g => g.Key).Select(g => $"{Jp.Name(g.Key)} {g.Count()}");
            if (res.Created.Count > 0) c.Out.WriteLine("  作成した状態: " + string.Join("・", byStatus));
            foreach (var w in res.Warnings.Take(20)) c.Out.WriteLine($"  警告: {w}");
            if (res.Warnings.Count > 20) c.Out.WriteLine($"  警告: ほか {res.Warnings.Count - 20} 件");
            if (res.Updated.Count > 0) c.Out.WriteLine($"  元の表で内容が変わった {res.Updated.Count} 件に「要確認」を付けました（人が確かめたら外します）");
            c.Log.Write(new ImportQaEvent(LogFileName.Of(fileName), res.Created.Count, res.Updated.Count, res.Skipped, res.Alternatives, res.Warnings.Count, sw.ElapsedMilliseconds, LogOutcome.Ok));
            return TraceApp.Ok;
        }
        catch (QaImportException e)
        {
            c.Err.WriteLine($"E_BAD_REQUEST: {e.Message}");
            c.Log.Write(new ImportQaEvent(LogFileName.Of(fileName), 0, 0, 0, 0, 0, sw.ElapsedMilliseconds, LogOutcome.Error));
            return TraceApp.Usage;
        }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    // ---- trace qa list ----
    public static int List(string? ledgerFlag, bool all, int days, string? status, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        var today = DateOnly.FromDateTime(c.Clock.GetLocalNow().DateTime);
        var blocking = snap.ChangeRequests.Values.SelectMany(cr => cr.Items.Where(i => i.WaitingFor.Count > 0).SelectMany(i => i.WaitingFor.Select(q => (q, item: i.Id)))).ToLookup(x => x.q, x => x.item);
        var counts = snap.Discussions.Values.GroupBy(q => q.Status).ToDictionary(g => g.Key, g => g.Count());
        c.Out.WriteLine($"協議事項 {snap.Discussions.Count} 件: " + string.Join("・", counts.OrderBy(k => k.Key).Select(k => $"{Jp.Name(k.Key)} {k.Value}")));

        int Elapsed(Discussion q) => q.Asked?.At is { } at && DateOnly.TryParse(at[..Math.Min(10, at.Length)], out var d) ? Math.Max(0, today.DayNumber - d.DayNumber) : -1;
        void Group(string title, Func<Discussion, bool> pick)
        {
            var qs = snap.Discussions.Values.Where(pick).OrderByDescending(Elapsed).ThenBy(q => q.Id, StringComparer.Ordinal).ToList();
            c.Out.WriteLine($"{title}（{qs.Count} 件）");
            foreach (var q in qs)
            {
                var el = Elapsed(q);
                var flags = new List<string>();
                if (el >= days && days > 0) flags.Add($"長期（{el} 日）");
                else if (el >= 0) flags.Add($"{el} 日");
                if (q.Asked?.By is { } by) flags.Add($"質問: {by}");
                if (q.Answered?.By is { } ab) flags.Add($"回答: {ab}");
                if (q.NeedsReview is not null) flags.Add("要確認（元の表が変わった）");
                if (blocking[q.Id].Any()) flags.Add($"止めているアイテム: {string.Join("・", blocking[q.Id])}");
                if (q.Alternatives.Count > 0) flags.Add($"案 {q.Alternatives.Count}");
                if (q.Status == QStatus.Withdrawn && q.WithdrawnReason is { } wr) flags.Add($"取り下げの理由: {wr}");
                if (q.Status == QStatus.Deferred && q.Deferred is { } df) flags.Add($"保留: {df.Reason}{(df.Until is { } u ? $"（{u} まで）" : "")}");
                c.Out.WriteLine($"  {q.Id} {q.Title}  [{string.Join(" / ", flags)}]");
            }
        }
        if (status is not null)
        {
            // 状態を 1 つ指定した個別リスト（例: --status 取り下げ。再協議に戻す相手を選ぶとき）
            var st = Enum.GetValues<QStatus>().Cast<QStatus?>().FirstOrDefault(x => Jp.Name(x!.Value) == status.Trim());
            if (st is null) { c.Err.WriteLine($"E_BAD_REQUEST: 状態が正しくありません: {status}（{string.Join(" / ", Enum.GetValues<QStatus>().Select(Jp.Name))}）"); return TraceApp.Usage; }
            Group(Jp.Name(st.Value), q => q.Status == st.Value);
            return TraceApp.Ok;
        }
        Group("未回答", q => q.Status == QStatus.Unanswered);
        Group("案提示・決定待ち", q => q.Status == QStatus.Proposed);
        if (all) { Group("保留", q => q.Status == QStatus.Deferred); Group("取り下げ", q => q.Status == QStatus.Withdrawn); Group("回答済み（決定不要）", q => q.Status == QStatus.Answered); Group("決定", q => q.Status == QStatus.Decided); }
        return TraceApp.Ok;
    }

    // ---- trace qa decide / link / wait ----
    static int Guard(CmdCtx c, Action act)
    {
        try { act(); return TraceApp.Ok; }
        catch (LedgerRequestException e) { c.Err.WriteLine($"{e.Code}: {e.Message}"); return TraceApp.Usage; }
        catch (LedgerException e) { c.Err.WriteLine($"{e.Code}: {e.Message}{(e.Retryable ? "（もう一度試せます）" : "")}"); return TraceApp.WriteFailed; }
    }

    public static int Decide(string? ledgerFlag, string q, string alt, string? by, string? at, string? note, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () =>
        {
            var before = LedgerStore.Load(dir);
            var oldAlt = before.Discussions.TryGetValue(q, out var bq) && bq.Status == QStatus.Decided ? bq.Decision?.Alternative : null;
            var d = QaOps.Decide(c.Session(dir), q, alt, by, at, note);
            c.Out.WriteLine($"決定しました: {d.Id} → 採用 {d.Decision!.Alternative}（{d.Decision.By}、{d.Decision.At}）");
            if (oldAlt is not null && oldAlt != d.Decision.Alternative && QaOps.DependentsOf(before, oldAlt) is { Count: > 0 } moved)
                c.Out.WriteLine($"決定が変わったので、{string.Join("・", moved)} の decided_by を {d.Decision.Alternative} に付け替えました（見直して、確かめたら trace item reconfirm）");
            Hint(dir, d.Id, c);
        });
    }

    // ---- 案の無い協議・決める前の扱い（0.57A） ----
    static int Mutate(string? ledgerFlag, CmdCtx c, Action<string> act)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => act(dir));
    }

    public static int Answer(string? ledgerFlag, string q, string text, string? by, string? at, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Answer(c.Session(dir), q, text, by, at); c.Out.WriteLine($"回答を記録しました: {d.Id}（状態: {Jp.Name(d.Status)}）"); Hint(dir, d.Id, c); });

    public static int Proceed(string? ledgerFlag, string q, string? reason, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Proceed(c.Session(dir), q, reason); c.Out.WriteLine($"追加回答なしで進めます: {d.Id}（状態: {Jp.Name(d.Status)}）"); Hint(dir, d.Id, c); });

    public static int Defer(string? ledgerFlag, string q, string reason, string? until, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Defer(c.Session(dir), q, reason, until); c.Out.WriteLine($"保留にしました: {d.Id}{(d.Deferred?.Until is { } u ? $"（{u} まで）" : "")}"); });

    public static int Withdraw(string? ledgerFlag, string q, string reason, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Withdraw(c.Session(dir), q, reason); c.Out.WriteLine($"取り下げました: {d.Id}"); });

    /// <summary>結論が出たら、波及先の確認がある旨を 1 行で知らせる（件数だけ。中身は <c>trace qa ripple</c>）。</summary>
    static void Hint(string dir, string qId, CmdCtx c)
    {
        var snap = LedgerStore.Load(dir);
        if (!snap.Discussions.TryGetValue(qId, out var q) || q.Status is not (QStatus.Decided or QStatus.Answered)) return;
        var (pairs, items) = LedgerRipple.For(snap, qId, AppHandlers.FeatureNeighbors(snap, dir, c.Clock));
        if (pairs.Count + items.Count > 0) c.Out.WriteLine($"波及先の確認: 未決の協議 {pairs.Count} 件・開発アイテム {items.Count} 件（trace qa ripple {qId}）");
    }

    public static int Ripple(string? ledgerFlag, string q, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        if (!snap.Discussions.TryGetValue(q, out var d)) { c.Err.WriteLine($"E_BAD_REQUEST: 協議事項が台帳にありません: {q}"); return TraceApp.Usage; }
        var neighbors = AppHandlers.FeatureNeighbors(snap, dir, c.Clock);
        var (pairs, items) = LedgerRipple.For(snap, q, neighbors);
        var open = d.Status is QStatus.Unanswered or QStatus.Proposed;
        if (!open && d.Status is not (QStatus.Decided or QStatus.Answered)) { c.Out.WriteLine($"{q} は「{Jp.Name(d.Status)}」です。波及先・関連する決定は、未決か結論済みの協議について出します"); return TraceApp.Ok; }
        c.Out.WriteLine(open ? $"{q}（{Jp.Name(d.Status)}）に関係しそうな、結論済みの協議: {pairs.Count} 件" : $"{q}（{Jp.Name(d.Status)}）の決定が効きそうな、未決の協議: {pairs.Count} 件・開発アイテム: {items.Count} 件");
        if (neighbors is null) c.Out.WriteLine("  ※ ソースの解析が無いので、同じ機能だけで探しています（データでつながる機能は trace scan --reverse の後）");
        foreach (var p in pairs)
        {
            var other = open ? p.Source : p.Subject;
            c.Out.WriteLine($"  {other}  {p.Via} {p.Feature}{(p.ViaFeature is { } v ? $" ↔ {v}" : "")}  [{p.SourceStatus}、{p.SourceOn}]");
            c.Out.WriteLine($"      → trace qa relate {p.Subject} {p.Source} --kind 関連|関係なし ／ trace qa resolve-by {p.Subject} {p.Source} --kind 付随解決|重複");
        }
        foreach (var i in items) c.Out.WriteLine($"  {i.Item}（{i.Cr}、{i.Status}）  {i.Via} {i.Feature}{(i.ViaFeature is { } v ? $" ↔ {v}" : "")}");
        return TraceApp.Ok;
    }

    public static int Relate(string? ledgerFlag, string q, string to, string kind, string? note, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir =>
        {
            if (!Jp.TryParse<RelatedKind>(kind, out var k) || k is not (RelatedKind.Related or RelatedKind.NotRelated)) throw new LedgerRequestException("--kind は 関連 / 関係なし のどちらかです（付随解決・重複は resolve-by）");
            var d = QaOps.Relate(c.Session(dir), q, to, k, note);
            c.Out.WriteLine($"記録しました: {d.Id} と {to} は「{kind}」");
        });

    public static int ResolveBy(string? ledgerFlag, string q, string by, string kind, string? note, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir =>
        {
            if (!Jp.TryParse<RelatedKind>(kind, out var k) || k is not (RelatedKind.ResolvedBy or RelatedKind.Duplicate)) throw new LedgerRequestException("--kind は 付随解決 / 重複 のどちらかです");
            var d = QaOps.ResolveBy(c.Session(dir), q, by, k, note);
            c.Out.WriteLine($"{(k == RelatedKind.ResolvedBy ? "付随して解決しました" : "重複として取り下げました")}: {d.Id}（根拠 {by}。状態: {Jp.Name(d.Status)}。止めているアイテムがあれば trace qa release --q {d.Id}）");
        });

    public static int AddQ(string? ledgerFlag, string title, string? question, string? parent, string[] refs, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Add(c.Session(dir), title, question, parent, refs); c.Out.WriteLine($"協議を起こしました: {d.Id}（未回答{(parent is null ? "" : $"、{parent} から派生")}）"); });

    public static int Reflect(string? ledgerFlag, string q, string? cr, string? summary, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var it = QaOps.Reflect(c.Session(dir), q, cr, summary); c.Out.WriteLine($"決定を反映するアイテムを足しました: {it.Id}（未着手。根拠の案 {it.DecidedBy}）"); });

    public static int Reopen(string? ledgerFlag, string q, string reason, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var d = QaOps.Reopen(c.Session(dir), q, reason); c.Out.WriteLine($"再協議に戻しました: {d.Id}（状態: {Jp.Name(d.Status)}。止めていたアイテムの待ちは戻りません。必要なら trace qa wait で結び直します）"); });

    public static int AltAdd(string? ledgerFlag, string q, string summary, string? pros, string? cons, CmdCtx c) =>
        Mutate(ledgerFlag, c, dir => { var a = QaOps.AddAlternative(c.Session(dir), q, summary, pros, cons); c.Out.WriteLine($"案を足しました: {a.Id}（状態は「案提示・決定待ち」。決めるのは trace qa decide {q} --alt {a.Id[(a.Id.LastIndexOf('-') + 1)..]}）"); });

    public static int Release(string? ledgerFlag, string? item, string? q, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () =>
        {
            var ids = QaOps.Release(c.Session(dir), item is null ? null : ItemCommand.Id(dir, item), q);
            c.Out.WriteLine($"待ちを解除しました: {ids.Count} 件（採用した案を decided_by に反映）");
            foreach (var id in ids) c.Out.WriteLine($"  {id}");
        });
    }

    public static int Link(string? ledgerFlag, string cr, string q, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => { var r = QaOps.Link(c.Session(dir), cr, q); c.Out.WriteLine($"結び付けました: {r.Id} ↔ {q}"); });
    }

    public static int Wait(string? ledgerFlag, string item, string q, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        return Guard(c, () => { var id = ItemCommand.Id(dir, item); QaOps.Wait(c.Session(dir), id, q); c.Out.WriteLine($"協議待ちにしました: {id}（止めている協議: {q}）"); });
    }
}
