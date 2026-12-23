using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

/// <summary>
/// 0.87A（spec 04 §4.9 [仮案-75]・[仮案-76]）: 「繰り返して流す・別の環境で流す」の案内。
/// 題材: StateScope の Android 対応で、起動直後の空の画面（実行時の順序）と移り変わりの途中の未定義（0.5 秒の揺れ）は、
/// 繰り返して流して初めて見え、API 33 だけの不具合はその版のエミュレータで流して初めて見えた。
/// 静的には「いつ・どこで壊れるか」は決まらないが、「何回・どこで流すか」は案内できる。どれも推定で、開発アイテムにはしない。
/// <list type="bullet">
/// <item><b>時間に依る変更</b>: 変えた部品の本文（文字列・注釈を除く）に待ち・時限・時刻・タイマー・出来事の購読がある。流すシナリオを <see cref="RepeatRuns"/> 回ほど繰り返す。</item>
/// <item><b>環境に依る変更</b>: 変えた部品が端末の中で動くコード（Java・Kotlin）か、基盤の版を見る分岐を含む。対象の各環境で流す（環境の組は定義に無いので人が決める）。</item>
/// <item><b>揺れている</b>: 流すシナリオの実行の記録（変更の日があればその日から）が 2 回以上あり、判定が混ざる。</item>
/// </list>
/// </summary>
public static partial class VerifyEngine
{
    public const string TimingKind = "時間に依る変更", EnvironmentKind = "環境に依る変更", FlakyKind = "揺れている";

    /// <summary>[仮案-75] 時間に依る変更で勧める繰り返しの回数（StateScope の手元の再確認で 20 回流して 0.5 秒の揺れが 4 回見えた規模から、まず 10 回）。</summary>
    public const int RepeatRuns = 10;

    [GeneratedRegex(@"\b(?<m>Task\.Delay|Thread\.Sleep|TimeSpan\.From\w+|Timeout(?!Exception)\w*|WaitAsync|CancelAfter|Stopwatch|DispatcherTimer|PeriodicTimer|new\s+(?:System\.Threading\.)?Timer|DateTime(?:Offset)?\.(?:Utc)?Now|Get(?:Utc|Local)Now|Environment\.TickCount\w*|SpinWait|setTimeout|setInterval)\b")]
    private static partial Regex CsTime();
    // 出来事の購読: obj.Event += (…) => / async … / On…・Handle…・…Handler（数の足し算 x += 1 は拾わない）
    [GeneratedRegex(@"\.(?<m>\w+)\s*\+=\s*(?:async\s*)?(?:\([^)]*\)\s*=>|\w+\s*=>|(?:On|Handle)\w*\s*;|\w*Handler\s*;)")]
    private static partial Regex CsSubscribe();
    [GeneratedRegex(@"\b(?<m>Thread\.sleep|postDelayed|SystemClock\.\w+|withTimeout\w*|delay|TimeUnit\.\w+|System\.currentTimeMillis|System\.nanoTime|await\w*|set\w*Listener|add\w*Listener|Handler)\s*\(")]
    private static partial Regex OtherTime();
    [GeneratedRegex(@"\b(?<m>OperatingSystem\.Is\w+|Environment\.OSVersion|RuntimeInformation\.\w+|SdkInt|ApiLevel|apiLevel|Build\.VERSION(?:\.\w+)?|SDK_INT|RequiresApi|TargetApi)\b")]
    private static partial Regex EnvBranch();
    [GeneratedRegex("\"(?:[^\"\\\\]|\\\\.)*\"|'(?:[^'\\\\]|\\\\.)'")]
    private static partial Regex Literal();

    /// <summary>部品の本文の行（文字列の中身・行の注釈は除く）。</summary>
    static IEnumerable<string> CodeLines(VUnit u, IReadOnlyDictionary<string, string[]> lines)
    {
        if (!lines.TryGetValue(u.File, out var text) || u.Start < 1) yield break;
        for (var i = u.Start; i <= Math.Min(text.Length, u.End); i++)
        {
            var l = Literal().Replace(text[i - 1], "\"\"");
            var c = l.IndexOf("//", StringComparison.Ordinal);
            yield return c >= 0 ? l[..c] : l;
        }
    }

    /// <summary>部品の時間の印（重ならない名前、出た順）。</summary>
    public static List<string> TimeMarks(VUnit u, IReadOnlyDictionary<string, string[]> lines)
    {
        var res = new List<string>();
        var other = u.Kind is "java" or "kt";
        foreach (var l in CodeLines(u, lines))
        {
            foreach (Match m in (other ? OtherTime() : CsTime()).Matches(l)) Add(m.Groups["m"].Value);
            if (!other) foreach (Match m in CsSubscribe().Matches(l)) Add($"{m.Groups["m"].Value} +=");
        }
        return res;
        void Add(string s) { if (!res.Contains(s)) res.Add(s); }
    }

    /// <summary>部品の環境の印: 基盤の版を見る分岐。Java・Kotlin は端末の中で動くこと自体を印にする。</summary>
    public static List<string> EnvMarks(VUnit u, IReadOnlyDictionary<string, string[]> lines)
    {
        var res = new List<string>();
        if (u.Kind is "java" or "kt") res.Add("端末の中で動く");
        foreach (var l in CodeLines(u, lines))
            foreach (Match m in EnvBranch().Matches(l))
                if (!res.Contains(m.Groups["m"].Value)) res.Add(m.Groups["m"].Value);
        return res;
    }

    static string Names(IEnumerable<(VUnit U, List<string> Marks)> hits) =>
        string.Join("; ", hits.Take(6).Select(h => $"{h.U.Name}（{string.Join("・", h.Marks.Take(4))}{(h.Marks.Count > 4 ? " ほか" : "")}）")) + (hits.Count() > 6 ? $" ほか {hits.Count() - 6}" : "");

    /// <summary>時間に依る変更・環境に依る変更の指摘（変えた部品のうちテストの側でないもの）。</summary>
    public static IEnumerable<VerifyFinding> TimingFindings(VerifyModel m, IEnumerable<VUnit> changed, IReadOnlyList<string> plan, IReadOnlyDictionary<string, RunSummary> runs, string? at)
    {
        var ch = changed.Where(u => !m.Tests.Side.Contains(u)).Distinct().OrderBy(u => u.Id, StringComparer.Ordinal).ToList();
        var time = ch.Select(u => (U: u, Marks: TimeMarks(u, m.Lines))).Where(x => x.Marks.Count > 0).ToList();
        if (time.Count > 0)
        {
            string runsNote = "";
            if (plan.Count > 0 && runs.Count > 0)   // 実行の記録を読んでいないときは回数を書かない（「0 回」と誤って読ませない）
            {
                var counts = plan.Select(s => (S: s, N: RunsSince(runs, s, at).Count)).ToList();
                var few = counts.Where(x => x.N < RepeatRuns).ToList();
                runsNote = few.Count == 0 ? $"。記録はどれも {RepeatRuns} 回以上"
                    : $"。記録{(at is null ? "" : "（変更の日から）")}: {string.Join("・", few.Take(6).Select(x => $"{x.S} {x.N} 回"))}{(few.Count > 6 ? " ほか" : "")}";
            }
            var advice = plan.Count > 0 ? $"流すシナリオ（{string.Join(" ", plan.Take(8))}{(plan.Count > 8 ? " ほか" : "")}）を {RepeatRuns} 回ほど繰り返して流し、review・fail の割合を見る（推定）{runsNote}"
                : "繰り返して流すシナリオが無い（変えた部品を実行するシナリオが無い）";
            yield return new VerifyFinding(TimingKind, string.Join(", ", time.Take(6).Select(x => x.U.Name)), null, $"待ち・時限・時刻・出来事の購読を含む: {Names(time)}。{advice}");
        }
        var env = ch.Select(u => (U: u, Marks: EnvMarks(u, m.Lines))).Where(x => x.Marks.Count > 0).ToList();
        if (env.Count > 0)
            yield return new VerifyFinding(EnvironmentKind, string.Join(", ", env.Take(6).Select(x => x.U.Name)), null,
                $"基盤の版を見る分岐・端末の中で動くコードを含む: {Names(env)}。対象の各環境（API の版・OS の版など）で流す（推定。環境の組は定義に無いので人が決める）");
    }

    /// <summary>シナリオの実行の記録（変更の日 at があればその日から。古い順）。</summary>
    static List<RunRecord> RunsSince(IReadOnlyDictionary<string, RunSummary> runs, string scenario, string? at) =>
        !runs.TryGetValue(scenario, out var r) ? []
        : (r.History ?? [new RunRecord(r.Run, r.Verdict, r.Start)]).Where(x => at is null || string.CompareOrdinal(x.Start.Length >= at.Length ? x.Start[..at.Length] : x.Start, at) >= 0).ToList();

    /// <summary>揺れている: 記録が 2 回以上で判定が混ざる。無ければ null。</summary>
    public static VerifyFinding? FlakyFinding(IReadOnlyDictionary<string, RunSummary> runs, string scenario, string? at)
    {
        var rs = RunsSince(runs, scenario, at);
        if (rs.Count < 2) return null;
        var by = rs.GroupBy(x => x.Verdict, StringComparer.Ordinal).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (by.Count < 2) return null;
        return new VerifyFinding(FlakyKind, null, scenario, $"記録 {rs.Count} 回{(at is null ? "" : "（変更の日から）")}: {string.Join("・", by.Select(g => $"{g.Key} {g.Count()}"))}（同じシナリオで判定が変わる。時間・環境に依る不具合か、定義の待ちの不足）");
    }
}
