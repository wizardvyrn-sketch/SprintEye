using TraceLoop.Analyzers.CSharp;
using TraceLoop.Core.Analysis;

namespace TraceLoop.Cli;

/// <summary>
/// 隠しコマンド <c>trace analyze &lt;フォルダ&gt;</c>: 台帳を使わずに、フォルダの C# を解析して analysis/1 を出す（golden の検査・手元の確認用）。
/// 出力の JSON には関数名が入るので、実データの出力はリポジトリに入れない。
/// </summary>
static class AnalyzeCommand
{
    public static int Run(string dir, string rootName, string? scm, string? outFile, CmdCtx c)
    {
        var full = Path.GetFullPath(dir, c.Cwd);
        if (!Directory.Exists(full)) { c.Err.WriteLine($"E_BAD_REQUEST: フォルダがありません: {full}"); return TraceApp.Usage; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var r = CSharpAnalyzer.Analyze(rootName, full, [], scm ?? "none");
        if (outFile is not null) File.WriteAllText(Path.GetFullPath(outFile, c.Cwd), r.ToJson(), new System.Text.UTF8Encoding(false));
        var cert = r.Calls.Count(x => x.Certainty == "確実");
        c.Out.WriteLine($"解析: 記号 {r.Symbols.Count}・入口 {r.Entries.Count}・呼び出し {r.Calls.Count}（確実 {cert}・推定 {r.Calls.Count - cert}）・データ {r.Data.Count}・分岐 {r.Branches.Count}・入力の品質 {r.Input.Level}（未解決 {r.Input.UnresolvedCalls}/{r.Input.Calls}）  {sw.ElapsedMilliseconds} ms");
        return TraceApp.Ok;
    }
}
