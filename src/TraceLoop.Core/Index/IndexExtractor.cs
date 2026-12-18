using TraceLoop.Core.Ledger;

namespace TraceLoop.Core.Index;

/// <summary>索引の 1 行（記録・開発アイテム・案）。</summary>
public sealed record EntityRow(string Id, char Kind, string? Parent, string File, string Status, string Title, string? CreatedAt, string? UpdatedAt, string SearchText);

/// <summary>つながり（保存する側のファイルにだけある向きの写し。逆向きは索引から引く。spec 03 §3.6.8）。</summary>
public sealed record LinkRow(string Src, string Dst, string Field);

/// <summary>
/// 記録から索引の行を取り出す。種類: F 機能・T 検査事項・C 変更要求・Q 協議事項、<c>i</c> 開発アイテム（親は C）、<c>a</c> 案（親は Q）。
/// つながりの項目名は <c>feature</c>・<c>merged_into</c>・<c>relation</c>・<c>start</c>・<c>question</c>・<c>screening</c>・<c>screening_item</c>・
/// <c>function</c>・<c>test</c>・<c>waiting_for</c>・<c>decided_by</c>・<c>parent</c>・<c>ref</c>・<c>decision</c>。
/// </summary>
public static class IndexExtractor
{
    public static (List<EntityRow> Rows, List<LinkRow> Links) Extract(Entity e, string file)
    {
        var rows = new List<EntityRow>();
        var links = new List<LinkRow>();
        void Link(string dst, string field) { if (!string.IsNullOrEmpty(dst)) links.Add(new LinkRow(e.Id, dst, field)); }
        string Text(params string?[] parts) => string.Join("\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

        switch (e)
        {
            case Feature f:
                rows.Add(new EntityRow(f.Id, 'F', null, file, Jp.Name(f.Status), f.Name, f.Created?.At, f.Updated?.At, Text(f.Name, f.Summary, f.Notes)));
                if (f.MergedInto is not null) Link(f.MergedInto, "merged_into");
                foreach (var r in f.Relations) if (r.To is not null) Link(r.To, "relation");
                break;
            case TestItem t:
                rows.Add(new EntityRow(t.Id, 'T', null, file, Jp.Name(t.Status), t.Statement, t.Created?.At, t.Updated?.At, Text(t.Statement, t.Notes)));
                Link(t.Feature, "feature");
                if (t.MergedInto is not null) Link(t.MergedInto, "merged_into");
                break;
            case ChangeRequest c:
                rows.Add(new EntityRow(c.Id, 'C', null, file, Jp.Name(c.Status), c.Title, c.Created?.At, c.Updated?.At, Text(c.Title, c.Background, c.Notes)));
                foreach (var s in c.Starts) if (s.Feature is not null) Link(s.Feature, "start");
                foreach (var q in c.Questions) Link(q, "question");
                foreach (var sc in c.Screening)
                {
                    if (sc.Target.Feature is not null) Link(sc.Target.Feature, "screening");
                    if (sc.Target.Test is not null) Link(sc.Target.Test, "screening");
                    if (sc.Item is not null) Link(sc.Item, "screening_item");
                }
                foreach (var it in c.Items)
                {
                    rows.Add(new EntityRow(it.Id, 'i', c.Id, file, Jp.Name(it.Status), it.Summary, it.Created?.At, it.Updated?.At, Text(it.Summary, it.Reason)));
                    void ItemLink(string? dst, string field) { if (dst is not null) links.Add(new LinkRow(it.Id, dst, field)); }
                    ItemLink(it.Function, "function"); ItemLink(it.Test, "test"); ItemLink(it.DecidedBy, "decided_by");
                    foreach (var w in it.WaitingFor) ItemLink(w, "waiting_for");
                }
                break;
            case Discussion q:
                rows.Add(new EntityRow(q.Id, 'Q', null, file, Jp.Name(q.Status), q.Title, q.Created?.At, q.Updated?.At, Text(q.Title, q.Question, q.Answer, q.Notes)));
                if (q.Parent is not null) Link(q.Parent, "parent");
                foreach (var r in q.Refs) Link(r.To, "ref");
                if (q.Decision is not null) Link(q.Decision.Alternative, "decision");
                foreach (var a in q.Alternatives)
                    rows.Add(new EntityRow(a.Id, 'a', q.Id, file, a.Outcome is { } o ? Jp.Name(o) : "", a.Summary, null, null, Text(a.Summary, a.Pros, a.Cons)));
                break;
        }
        return (rows, links);
    }
}
