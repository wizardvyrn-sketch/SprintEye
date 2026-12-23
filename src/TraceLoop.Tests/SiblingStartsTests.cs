using TraceLoop.Core.Analysis;
using TraceLoop.Core.Impact;
using TraceLoop.Core.Index;

namespace TraceLoop.Tests;

/// <summary>
/// 0.84A（spec 04 §4.3 [仮案-72]）: 種類の追加の起点（<c>trace impact --sibling</c>）。
/// 題材の元: StateScope で goto・reload と並べて back を足したとき、準備の除外の一覧（<c>TerminalRuntime.PrepareAsync</c>）などに足し忘れが出た。
/// 語の起点では同じ名前の別物（画面の読み直しの Reload）が混ざる。
/// </summary>
public class SiblingStartsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sib-" + Guid.NewGuid().ToString("N"));

    public SiblingStartsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly string[] Source =
    [
        "class Steps {",                                                   // 1
        "  string Label(string a) => a switch { \"goto\" => \"goto\", \"reload\" => \"reload\", _ => a };", // 2  文字列の定数
        "  bool Prepare(string a) {",                                      // 3
        "    if (a is \"probe\" or \"goto\" or \"reload\") return false;",   // 4  文字列の定数
        "    return true;",                                                // 5
        "  }",                                                             // 6
        "  void Ordered(Action d) {",                                      // 7
        "    if (d.Reload) Add(\"x\");",                                    // 8  欄（呼び出しでない名前）
        "  }",                                                             // 9
        "  void Reload() { Load(); }",                                     // 10 同じ名前の関数（名前そのものは数えない）
        "  void OnStartup() { Reload(); }",                                // 11 呼び出し（数えない）
        "  void Text() { Show(\"reload the page\"); }",                    // 12 文字列の一部（数えない）
        "  void Note() { Run(); // reload later",                          // 13 注釈（数えない）
        "  }",                                                             // 14
        "}",                                                               // 15
    ];

    static AnalysisSymbol Fn(string name, int from, int to) => new($"M:Steps.{name}", "関数", "p", "Steps.cs", "T:Steps", "v1:0", null, null, [from, to]);

    static AnalysisGraph Graph() => new(
        [Fn("Label", 2, 2), Fn("Prepare", 3, 6), Fn("Ordered", 7, 9), Fn("Reload", 10, 10), Fn("OnStartup", 11, 11), Fn("Text", 12, 12), Fn("Note", 13, 14)],
        [], [], [], []);

    [Fact]
    public void Literal_and_member_uses_are_starts_calls_names_and_comments_are_not()
    {
        File.WriteAllLines(Path.Combine(_dir, "Steps.cs"), Source);
        var h = Assert.Single(SiblingStarts.Find(Graph(), _dir, ["reload"]));
        Assert.Equal(["M:Steps.Label", "M:Steps.Ordered", "M:Steps.Prepare"], h.Symbols);
        Assert.Equal(2, h.ByLiteral);
        Assert.Equal(1, h.ByMember);

        // 語ごとに数える。合わない語は 0 件（理由は CLI が書く）
        var two = SiblingStarts.Find(Graph(), _dir, ["goto", "nothing"]);
        Assert.Equal(["M:Steps.Label", "M:Steps.Prepare"], two[0].Symbols);
        Assert.Empty(two[1].Symbols);

        // 種類の起点は記号そのもので指す起点になり、語の起点と違って同じ名前の関数（Reload・OnStartup）を起点にしない
        var r = ImpactEngine.Rank(Graph(), new ImpactStart([], [], [], h.Symbols));
        Assert.Equal(3, r.AllStarts);
    }

    [Fact]
    public void Unreadable_source_is_an_error_not_a_silent_fallback()
    {
        // ソースが 1 つも読めなければ例外（黙って 0 件や語の起点に替えない）
        Assert.Throws<IOException>(() => SiblingStarts.Find(Graph(), Path.Combine(_dir, "missing"), ["reload"]));
    }
}
