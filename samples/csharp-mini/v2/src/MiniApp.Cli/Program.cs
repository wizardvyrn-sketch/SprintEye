using MiniApp.Core;
using MiniApp.Report;

namespace MiniApp.Cli;

public static class Program
{
    public static int Main(string[] args)
    {
        var service = new MemoService(new InMemoryMemoRepository());
        service.Changed += OnChanged;
        if (args.Length >= 2 && args[0] == "add")
        {
            service.Add(args[1], args.Length > 2 ? args[2] : "", args.Skip(3).ToArray());
            return 0;
        }
        if (args.Length >= 2 && args[0] == "search")
        {
            foreach (var m in service.Search(args[1])) Console.WriteLine(MemoService.Format(m));
            return 0;
        }
        Console.WriteLine(MemoReport.Summarize(service));
        return 0;
    }

    private static void OnChanged(object? sender, EventArgs e) => Console.WriteLine("changed");
}
