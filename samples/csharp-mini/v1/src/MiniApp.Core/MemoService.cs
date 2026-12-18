namespace MiniApp.Core;

public sealed class MemoService
{
    private readonly IMemoRepository _repo;

    public MemoService(IMemoRepository repo) => _repo = repo;

    public event EventHandler? Changed;

    public void Add(string title) => Add(title, "");

    public void Add(string title, string body)
    {
        var memo = new Memo(Normalize(title), body, DateTime.UtcNow);
        _repo.Save(memo);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IEnumerable<Memo> Search(string keyword)
    {
        foreach (var m in _repo.All())
            if (m.Title.Contains(keyword) || m.Body.Contains(keyword))
                yield return m;
    }

    public int Count() => _repo.All().Count;

    public static string Format(Memo memo) => $"{memo.At:yyyy-MM-dd} {memo.Title}";

    public void Archive(Memo memo)
    {
        _repo.Save(memo);
    }

    private static string Normalize(string s) => s.Trim();
}
