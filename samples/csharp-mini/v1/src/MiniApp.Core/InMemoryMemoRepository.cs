namespace MiniApp.Core;

public sealed class InMemoryMemoRepository : IMemoRepository
{
    private readonly List<Memo> _items = new();

    public void Save(Memo memo) => _items.Add(memo);

    public IReadOnlyList<Memo> All() => _items;
}
