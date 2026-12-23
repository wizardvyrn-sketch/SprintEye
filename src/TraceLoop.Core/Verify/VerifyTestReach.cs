using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

/// <summary>
/// 0.84A（spec 04 §4.9 [仮案-71]）: 単体テストの届き方。C# の部品だけを見る。
/// <list type="bullet">
/// <item>テストの関数 = 宣言の直前（属性）に <c>[Fact]</c>・<c>[Theory]</c>・<c>[Test]</c>・<c>[TestMethod]</c>・<c>[DataTestMethod]</c>・<c>[TestCase]</c> のある部品。</item>
/// <item>テストの側 = テストの関数を含むプロジェクト（<see cref="VUnit.Dir"/>）の部品（偽物・補助の関数も）。変えてもテストの届き方は問わない。</item>
/// <item>届く = テストの関数から、プロセスの中の辺（解析の呼び出し・名前の呼び出し・登録）でたどれる。HTTP・URL・メッセージの辺（プロセスをまたぐ）は使わない。</item>
/// <item>偽物 = テストの側の型で、届かない部品の型と同じ interface（<c>I</c> + 大文字で始まる名前で、解析したソースに宣言のあるもの）を継承に書いたもの。テストはその偽物を通り、本物は通らない（推定）。</item>
/// </list>
/// 題材: StateScope の Android 対応で、単体テストをすり抜けた 2 件（入れ直し後の中止・<c>"id": null</c>）はどちらも、テストが届かない関数の中にあった
/// （docs/review/impact-analysis-enhancement-study-2026-12-20.md）。
/// </summary>
public sealed record TestReach(int Roots, IReadOnlySet<VUnit> Side, IReadOnlySet<VUnit> Reached, IReadOnlyDictionary<string, IReadOnlyList<string>> FakesByInterface)
{
    public static readonly TestReach None = new(0, new HashSet<VUnit>(), new HashSet<VUnit>(), new Dictionary<string, IReadOnlyList<string>>());
}

public static partial class VerifyEngine
{
    [GeneratedRegex(@"^\s*\[\s*(Fact|Theory|Test|TestMethod|DataTestMethod|TestCase|SkippableFact|SkippableTheory)\b")] private static partial Regex TestAttr();
    // 型の宣言と継承の並び: class X<T> : Base, IFoo where …  / record X(…) : IFoo
    [GeneratedRegex(@"\b(?:class|struct|record)\s+([A-Za-z_]\w*)(?:<[^>]*>)?(?:\s*\([^)]*\))?\s*:\s*([^{\r\n]+)")] private static partial Regex TypeBases();
    [GeneratedRegex(@"\bI[A-Z]\w*")] private static partial Regex InterfaceName();
    [GeneratedRegex(@"\binterface\s+(I[A-Z]\w*)")] private static partial Regex InterfaceDecl();

    /// <summary>テストの関数・テストの側・届く部品・interface ごとの偽物を求める。</summary>
    public static TestReach ComputeTestReach(IReadOnlyList<VUnit> units, Dictionary<VUnit, HashSet<VUnit>> edges, Dictionary<(VUnit, VUnit), string> why,
        IReadOnlyDictionary<string, string[]> lines)
    {
        var cs = units.Where(u => u.Kind == "cs").ToList();
        var roots = cs.Where(u => IsTestFunction(u, lines)).ToList();
        if (roots.Count == 0) return TestReach.None;
        var testDirs = roots.Select(u => u.Dir).ToHashSet(StringComparer.Ordinal);
        var side = cs.Where(u => testDirs.Contains(u.Dir)).ToHashSet();
        // プロセスの中の辺だけ（プロセスをまたぐ経路は単体テストからは通らない）
        var inProc = new Dictionary<VUnit, HashSet<VUnit>>();
        foreach (var (a, bs) in edges)
            foreach (var b in bs)
                if (!why.TryGetValue((a, b), out var w) || !(w.StartsWith("HTTP ", StringComparison.Ordinal) || w.StartsWith("URL ", StringComparison.Ordinal) || w.StartsWith("message ", StringComparison.Ordinal)))
                    (inProc.TryGetValue(a, out var set) ? set : inProc[a] = new()).Add(b);
        var reached = Closure(roots, inProc);
        // テストの側の型が継承に書いた interface → その型の名前。interface は解析したソースで宣言したものだけ（IDisposable などの枠組みのものは偽物の手掛かりにならない）
        var declared = lines.Values.SelectMany(t => t).SelectMany(l => InterfaceDecl().Matches(l).Select(m => m.Groups[1].Value)).ToHashSet(StringComparer.Ordinal);
        var fakes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var f in side.Select(u => u.File).Distinct(StringComparer.Ordinal))
            foreach (var (type, ifs) in TypeInterfaces(lines.GetValueOrDefault(f) ?? []))
                foreach (var i in ifs.Where(declared.Contains))
                    if (!(fakes.TryGetValue(i, out var l) ? l : fakes[i] = []).Contains(type)) fakes[i].Add(type);
        return new TestReach(roots.Count, side, reached, fakes.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.Order(StringComparer.Ordinal).ToList(), StringComparer.Ordinal));
    }

    static bool IsTestFunction(VUnit u, IReadOnlyDictionary<string, string[]> lines)
    {
        if (!lines.TryGetValue(u.File, out var text)) return false;
        // 属性は宣言の行か、その直前に続く属性・空行・注釈の行（ほかの行で止める: 前の関数の属性を拾わない）。
        // 部品の範囲が属性から始まる解析もあるので、最初の行が属性なら、属性の続く間だけ下へも見る（宣言の次の行 = 次の関数の属性は拾わない）
        static bool Soft(string l) => l.Length == 0 || l.StartsWith('[') || l.StartsWith("//", StringComparison.Ordinal);
        for (var i = u.Start; i <= text.Length && i >= 1; i++)
        {
            var l = text[i - 1].TrimStart();
            if (TestAttr().IsMatch(l)) return true;
            if (!l.StartsWith('[')) break;
        }
        for (var i = u.Start - 1; i >= Math.Max(1, u.Start - 8); i--)
        {
            var l = text[i - 1].TrimStart();
            if (!Soft(l) || !AttrOnly(l)) return false;   // 属性の後ろに宣言がある行（1 行のテスト）は前の関数のもの
            if (TestAttr().IsMatch(l)) return true;
        }
        return false;
    }

    /// <summary>属性だけの行か（<c>[A] [B(1)]</c>。後ろに宣言の続く <c>[Fact] public void A() { }</c> は違う）。空行・注釈も属性だけの行に数える。</summary>
    static bool AttrOnly(string l) => !l.StartsWith('[') || Regex.Replace(l, @"\[[^\]]*\]", "").Trim() is var rest && (rest.Length == 0 || rest.StartsWith("//", StringComparison.Ordinal));

    static IEnumerable<(string Type, List<string> Interfaces)> TypeInterfaces(string[] text)
    {
        foreach (var l in text)
        {
            var m = TypeBases().Match(l);
            if (!m.Success) continue;
            var bases = m.Groups[2].Value;
            var cut = bases.IndexOf(" where ", StringComparison.Ordinal);
            if (cut >= 0) bases = bases[..cut];
            var ifs = InterfaceName().Matches(bases).Select(x => x.Value).Distinct(StringComparer.Ordinal).ToList();
            if (ifs.Count > 0) yield return (m.Groups[1].Value, ifs);
        }
    }

    /// <summary>
    /// 変えた部品のうち、単体テストが届かないもの（C# の、テストの側でない部品）。偽物の注記つき。テストの関数が 1 本も無ければ null（届き方は見ない）。
    /// </summary>
    public static VerifyFinding? TestReachFinding(TestReach t, IEnumerable<VUnit> changed, IReadOnlyDictionary<string, string[]> lines)
    {
        if (t.Roots == 0) return null;
        var miss = changed.Where(u => u.Kind == "cs" && !t.Side.Contains(u) && !t.Reached.Contains(u)).OrderBy(u => u.Id, StringComparer.Ordinal).ToList();
        if (miss.Count == 0) return null;
        var names = miss.Select(u => u.Name).Distinct(StringComparer.Ordinal).ToList();
        var detail = "（変えた部品）に、どの単体テストも呼び出しでたどり着かない";
        // 偽物: 届かない部品の型が継承に書いた interface を、テストの側の型も書いている
        var notes = new List<string>();
        foreach (var file in miss.Select(u => u.File).Distinct(StringComparer.Ordinal))
            foreach (var (type, ifs) in TypeInterfaces(lines.GetValueOrDefault(file) ?? []))
            {
                if (!miss.Any(u => u.File == file && u.Name.Split('.')[0] == type)) continue;
                foreach (var i in ifs)
                    if (t.FakesByInterface.TryGetValue(i, out var fs) && fs.Where(f => f != type).ToList() is { Count: > 0 } others)
                        notes.Add($"{type} の interface {i} はテストの側の {string.Join("・", others)} も実装している（テストは偽物を通り、本物の {type} は通らない・推定）");
            }
        if (notes.Count > 0) detail += "。" + string.Join("。", notes.Distinct(StringComparer.Ordinal));
        // Point に届かない部品の名前（並び。開発アイテムの要約に使う）を入れる
        return new VerifyFinding(TestReachKind, string.Join(", ", names.Take(6)) + (names.Count > 6 ? $" ほか {names.Count - 6}" : ""), null, detail);
    }

    public const string TestReachKind = "単体テストが届かない";
}
