using TraceLoop.Core.Ledger;

namespace TraceLoop.Cli;

/// <summary><c>trace backlog</c>（未了の一覧）と <c>trace report</c>（保守資料の出力）。台帳を読むだけ（spec 04 §4.8）。</summary>
static class ReportCommand
{
    public static int Backlog(string? ledgerFlag, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        if (!snap.Loadable) { c.Err.WriteLine("E_LEDGER_INVALID: 台帳を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }
        var groups = BacklogView.Compute(snap);
        if (groups.Count == 0) { c.Out.WriteLine("未了のアイテム・未決の協議はありません"); return TraceApp.Ok; }
        int items = groups.Sum(g => g.Items.Count), qs = groups.Sum(g => g.Questions.Count);
        c.Out.WriteLine($"未了 アイテム {items}・未決の協議 {qs}（終わっていない変更要求 {groups.Count(g => g.Id.Length > 0)} 件）");
        foreach (var g in groups)
        {
            c.Out.WriteLine(g.Id.Length == 0 ? $"■ {g.Title}" : $"■ {g.Id} {g.Title}（{Jp.Name(g.Status!.Value)}）");
            foreach (var i in g.Items) c.Out.WriteLine($"    {i.Id}  {Jp.Name(i.Status),-6} {Jp.Name(i.Kind),-4} {Cut(i.Summary)}");
            foreach (var q in g.Questions) c.Out.WriteLine($"    {q.Id}  {Jp.Name(q.Status)}  {Cut(q.Title)}");
        }
        return TraceApp.Ok;
    }

    static string Cut(string s) => s.Length <= 70 ? s : s[..70] + "…";

    public static int Report(string? ledgerFlag, string? outDir, CmdCtx c)
    {
        var (dir, rc) = Commands.Open(ledgerFlag, c);
        if (dir is null) return rc;
        var snap = LedgerStore.Load(dir);
        if (!snap.Loadable) { c.Err.WriteLine("E_LEDGER_INVALID: 台帳を読めません（`trace check` で原因を確認してください）"); return TraceApp.Usage; }
        var target = Path.GetFullPath(string.IsNullOrWhiteSpace(outDir) ? c.Cwd : outDir, c.Cwd);
        // ソースは読むだけ（書き込まない）。ソースのフォルダの中には出さない
        foreach (var (name, path) in snap.Local?.Roots ?? new Dictionary<string, string>())
        {
            var root = Path.GetFullPath(path).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if ((target.TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            { c.Err.WriteLine($"E_BAD_REQUEST: ソース（root {name}）の中には出力しません。--out で別のフォルダを指定してください"); return TraceApp.Usage; }
        }
        var revs = new Dictionary<string, string?>();
        foreach (var r in snap.Config!.Roots)
            if (snap.Local?.Roots.TryGetValue(r.Name, out var p) == true && Directory.Exists(p)) revs[r.Name] = MaintenanceReport.ReadGitRev(p);
        var now = c.Clock.GetLocalNow();
        var doc = MaintenanceReport.Build(snap, now, DiagCommand.AppVersion(), revs);
        try
        {
            Directory.CreateDirectory(target);
            var safe = System.Text.RegularExpressions.Regex.Replace(snap.Config.System, @"[\\/:*?""<>|\s]+", "_");
            var stem = Path.Combine(target, $"{safe}-maintenance-{now:yyyyMMdd}");
            var utf8 = new System.Text.UTF8Encoding(false);
            File.WriteAllText(stem + ".html", doc.ToHtml(), utf8);
            File.WriteAllText(stem + ".md", doc.ToMarkdown(), utf8);
            c.Out.WriteLine($"保守資料を出力しました（台帳は読んだだけで、何も変えていません）:\n  {stem}.html\n  {stem}.md");
            c.Out.WriteLine($"  機能 {snap.Features.Count}・変更要求 {snap.ChangeRequests.Count}・協議 {snap.Discussions.Count}。取り込みのまま確認していない記録には「下書き」と印が付いています");
            return TraceApp.Ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { c.Err.WriteLine($"E_BAD_REQUEST: 出力できません: {e.Message}"); return TraceApp.Usage; }
    }
}
