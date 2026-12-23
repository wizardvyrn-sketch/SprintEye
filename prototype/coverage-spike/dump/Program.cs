// 使い捨て（coverage-spike）: dotnet run -- <ソースのフォルダ> <出力 JSON> [除外のパターン…]
using TraceLoop.Analyzers.CSharp;

if (args.Length < 2) { Console.Error.WriteLine("usage: dump <source dir> <out.json> [exclude...]"); return 2; }
var result = CSharpAnalyzer.Analyze("app", args[0], args.Skip(2));
File.WriteAllText(args[1], result.ToJson());
Console.WriteLine($"symbols {result.Symbols.Count}, calls {result.Calls.Count}, entries {result.Entries.Count}, input {result.Input.Level}");
return 0;
