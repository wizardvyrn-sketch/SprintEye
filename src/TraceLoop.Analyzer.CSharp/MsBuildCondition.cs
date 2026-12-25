using System.Text.RegularExpressions;

namespace TraceLoop.Analyzers.CSharp;

/// <summary>
/// csproj の Condition の評価（0.88A、[仮案-77]）。読むのは <c>'…' == '…'</c>・<c>!=</c> と、それを And / Or でつないだ形だけ（MSBuild と同じく大文字小文字を区別せず、And が Or より強い）。
/// 変数は、選んだ TFM・Debug・AnyCPU と、それまでに読んだ設定。括弧・関数・知らない変数が要るものは null（評価できない）を返し、呼び出し側が注記に出す。
/// </summary>
public static partial class MsBuildCondition
{
    [GeneratedRegex(@"^\s*'([^']*)'\s*(==|!=)\s*'([^']*)'\s*$")] private static partial Regex Compare();
    [GeneratedRegex(@"\$\((\w+)\)")] private static partial Regex Variable();
    // つなぎの語は引用符の外だけ（後ろの引用符の数が偶数）
    [GeneratedRegex(@"\s+or\s+(?=(?:[^']*'[^']*')*[^']*$)", RegexOptions.IgnoreCase)] private static partial Regex Or();
    [GeneratedRegex(@"\s+and\s+(?=(?:[^']*'[^']*')*[^']*$)", RegexOptions.IgnoreCase)] private static partial Regex And();

    public static bool? Eval(string condition, IReadOnlyDictionary<string, string> props, string tfm)
    {
        if (condition.Trim().Length == 0) return true;
        // 3 値の論理: Or は 1 つでも真なら真、And は 1 つでも偽なら偽。決まらなければ null
        bool? any = false;
        foreach (var o in Or().Split(condition))
        {
            bool? all = true;
            foreach (var t in And().Split(o)) { var v = Term(t, props, tfm); if (v == false) { all = false; break; } if (v is null) all = null; }
            if (all == true) return true;
            if (all is null) any = null;
        }
        return any;
    }

    static bool? Term(string term, IReadOnlyDictionary<string, string> props, string tfm)
    {
        var m = Compare().Match(term);
        if (!m.Success || Expand(m.Groups[1].Value, props, tfm) is not { } l || Expand(m.Groups[3].Value, props, tfm) is not { } r) return null;
        return l.Equals(r, StringComparison.OrdinalIgnoreCase) == (m.Groups[2].Value == "==");
    }

    static string? Expand(string text, IReadOnlyDictionary<string, string> props, string tfm)
    {
        var known = true;
        var x = Variable().Replace(text, v => v.Groups[1].Value switch
        {
            "TargetFramework" => tfm,
            "Configuration" => "Debug",
            "Platform" => "AnyCPU",
            var n when props.TryGetValue(n, out var pv) => pv,
            _ => Unknown(),
        });
        return known && !x.Contains("$(") ? x : null;
        string Unknown() { known = false; return ""; }
    }
}
