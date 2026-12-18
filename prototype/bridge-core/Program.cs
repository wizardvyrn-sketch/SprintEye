using System.Text;
using WindowSpike;

// bridge-core: 契約 v1 の headless テスト・TypeScript の型の生成・適合の記録（R-17。Linux の CI で動く）
//   dotnet run -- test                          契約のテスト（0 = 全部合格）
//   dotnet run -- gen-ts --out <file>           登録から TypeScript の型を生成
//   dotnet run -- transcript --out <file>       本物の出力の記録（画面側の適合テストの入力）
Console.OutputEncoding = new UTF8Encoding(false);
string Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : throw new ArgumentException("missing " + name); }
switch (args.FirstOrDefault())
{
    case "test": return await BridgeTest.RunAsync(Console.Out);
    case "gen-ts": File.WriteAllText(Arg("--out"), TsGen.Generate(), new UTF8Encoding(false)); Console.WriteLine("wrote " + Arg("--out")); return 0;
    case "transcript": return await BridgeTest.TranscriptAsync(Arg("--out"));
    default: Console.Error.WriteLine("usage: test | gen-ts --out <file> | transcript --out <file>"); return 2;
}
