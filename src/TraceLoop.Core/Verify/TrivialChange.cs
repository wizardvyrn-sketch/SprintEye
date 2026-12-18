using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

/// <summary>中身の無い変更の種類（C）。<see cref="VersionOnly"/> = 版番号の更新だけ・<see cref="WhitespaceOnly"/> = 空白・改行・インデントだけ。</summary>
public enum TrivialKind { None, VersionOnly, WhitespaceOnly }

/// <summary>
/// 増減した行の組から、変更が「中身の無い変更」かを判定する純粋な関数（C、[仮案-62]）。人が「対象外」にする候補を示すのに使う（自動では対象外にしない）。
/// 版番号 = <c>0.73B</c>・<c>1.2.3</c>・<c>1.2.3.4</c> の形。伏せて（<c>#</c> に替えて）消した行と足した行が 1 行ずつ一致するなら、版番号だけの更新。
/// <b>依存パッケージの版（<c>PackageReference</c>・<c>PackageVersion</c>・JSON の依存）は含めない</b>（中身の変更）。
/// </summary>
public static partial class TrivialChange
{
    [GeneratedRegex(@"\d+(?:\.\d+){1,3}[A-Za-z]?")]
    private static partial Regex Version();

    [GeneratedRegex(@"PackageReference|PackageVersion|""\s*:\s*""[\^~>=<]*\d|^\s*[A-Za-z0-9_.\-]+\s*[=<>~!]=\s*\d", RegexOptions.IgnoreCase)]
    private static partial Regex Dependency();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    /// <summary>消した行と足した行（1 つのまとまり）の判定。どちらかが空（行の追加・削除だけ）なら None（空行だけの増減は空白のみ）。</summary>
    public static TrivialKind Classify(IReadOnlyList<string> removed, IReadOnlyList<string> added)
    {
        if (removed.Count == 0 && added.Count == 0) return TrivialKind.None;
        // 空白・改行・インデントだけ（空行の増減を含む）
        if (Spaces().Replace(string.Concat(removed), "") == Spaces().Replace(string.Concat(added), "")) return TrivialKind.WhitespaceOnly;
        if (removed.Count == 0 || removed.Count != added.Count) return TrivialKind.None;
        var any = false;
        for (var i = 0; i < removed.Count; i++)
        {
            if (removed[i].Trim() == added[i].Trim()) continue;
            if (Dependency().IsMatch(removed[i]) || Dependency().IsMatch(added[i])) return TrivialKind.None;
            var a = Version().Replace(removed[i], "#").Trim();
            var b = Version().Replace(added[i], "#").Trim();
            if (a != b || !Version().IsMatch(removed[i]) || !Version().IsMatch(added[i])) return TrivialKind.None;
            any = true;
        }
        return any ? TrivialKind.VersionOnly : TrivialKind.None;
    }

    /// <summary>1 ファイルの判定: まとまり（hunk）が全部中身の無い変更なら、その種類（版番号が 1 つでもあれば VersionOnly）。</summary>
    public static TrivialKind ClassifyFile(IReadOnlyList<(IReadOnlyList<string> Removed, IReadOnlyList<string> Added)> hunks)
    {
        if (hunks.Count == 0) return TrivialKind.None;
        var kinds = hunks.Select(h => Classify(h.Removed, h.Added)).ToList();
        if (kinds.Any(k => k == TrivialKind.None)) return TrivialKind.None;
        return kinds.Contains(TrivialKind.VersionOnly) ? TrivialKind.VersionOnly : TrivialKind.WhitespaceOnly;
    }
}
