using MiniApp.Core;

namespace MiniApp.Report;

public static class MemoReport
{
    public static string Summarize(MemoService service) => $"{service.Count()} memos";
}
