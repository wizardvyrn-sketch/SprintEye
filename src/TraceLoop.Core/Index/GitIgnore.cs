using TraceLoop.Core.Verify;

namespace TraceLoop.Core.Index;

/// <summary>
/// git の無視の指定（<c>.gitignore</c> など）に当たるファイル・フォルダを、解析の除外に足す（I、[仮案-64]）。git の root だけ。読むだけ（<c>git ls-files --others --ignored</c>）。
/// 版の管理に載っていて無視の指定にも当たるファイルは、除かない（載せた人の意図を優先）。git が読めないときは足さず、理由を <see cref="Result.Note"/> に返す（黙って飛ばさない）。
/// </summary>
public static class GitIgnore
{
    public const int Max = 2000;

    /// <param name="Globs">除外に足す指定（フォルダは <c>dir/**</c>、ファイルはそのパス）。既存の除外に当たるものは含めない。</param>
    /// <param name="Note">読めなかった・多すぎて打ち切った理由。無ければ null。</param>
    public sealed record Result(IReadOnlyList<string> Globs, string? Note);

    public static Result Extra(string dir, IReadOnlyList<string> already)
    {
        var o = VerifyDiff.Git(dir, ["ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"], out var err);
        if (o is null) return new Result([], $"git の無視の指定を読めませんでした（{err}）。除外には使っていません");
        var have = new GlobSet(already);
        var globs = new List<string>();
        var total = 0;
        foreach (var raw in o.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var p = raw.Replace('\\', '/');
            var isDir = p.EndsWith('/');
            if (have.IsMatch(isDir ? p + "_" : p)) continue;
            total++;
            if (globs.Count < Max) globs.Add(isDir ? p + "**" : p);
        }
        return new Result(globs, total > Max ? $"git の無視の指定に当たるものが {total} 件あり、先頭の {Max} 件だけ除外に使いました" : null);
    }
}
