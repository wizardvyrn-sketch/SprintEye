namespace MiniApp.Core;

public interface IMemoRepository
{
    void Save(Memo memo);
    IReadOnlyList<Memo> All();
}
