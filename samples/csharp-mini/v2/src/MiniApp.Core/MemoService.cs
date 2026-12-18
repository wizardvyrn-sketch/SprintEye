namespace MiniApp.Core;

public sealed class MemoService
{
    private readonly IMemoRepository _repo;

    public MemoService(IMemoRepository repo) => _repo = repo;

    public event EventHandler? Changed;

    public void Add(string title) => Add(title, "", Array.Empty<string>());

    public void Add(string title, string body, string[] tags)
    {
        var memo = new Memo(Clean(title), body, DateTime.UtcNow, tags);
        _repo.Save(memo);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IEnumerable<Memo> Search(string keyword)
    {
        foreach (var m in _repo.All())
            if (m.Title.Contains(keyword, StringComparison.OrdinalIgnoreCase) || m.Body.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                yield return m;
    }

    public int Count() => _repo.All().Count;

    public static string Format(Memo memo) => $"{memo.At:yyyy-MM-dd} {memo.Title}";

    public IEnumerable<string> Tags() => _repo.All().SelectMany(m => m.Tags).Distinct();

    private static string Clean(string s) => s.Trim();
}
