using System.Text;
using TraceLoop.Cli;

Console.OutputEncoding = new UTF8Encoding(false);
return await TraceApp.RunAsync(args, Console.Out, Console.Error);
