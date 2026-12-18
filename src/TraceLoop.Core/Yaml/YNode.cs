namespace TraceLoop.Core.Yaml;

/// <summary>読んだ YAML の木。台帳の読み書きの土台（spec 03 §3.6.2）。行番号は検査のメッセージに使う。</summary>
public abstract class YNode
{
    public int Line { get; init; }
}

public enum YKind { Null, Bool, Int, Float, Str }

public sealed class YScalar : YNode
{
    public YKind Kind { get; init; }
    public string? Text { get; init; }      // Str のとき
    public long Int { get; init; }
    public double Float { get; init; }
    public bool Bool { get; init; }

    public static YScalar Str(string s, int line = 0) => new() { Kind = YKind.Str, Text = s, Line = line };
    public static YScalar Num(long n, int line = 0) => new() { Kind = YKind.Int, Int = n, Line = line };
    public static YScalar Flag(bool b, int line = 0) => new() { Kind = YKind.Bool, Bool = b, Line = line };
    public static YScalar Null(int line = 0) => new() { Kind = YKind.Null, Line = line };
}

public sealed record YEntry(string Key, YNode Value, int Line);

public sealed class YMap : YNode
{
    public readonly List<YEntry> Entries = [];

    public bool Has(string key) => Entries.Any(e => e.Key == key);
    public YNode? Get(string key) => Entries.FirstOrDefault(e => e.Key == key)?.Value;
    public void Add(string key, YNode value, int line = 0) => Entries.Add(new YEntry(key, value, line));
}

public sealed class YSeq : YNode
{
    public readonly List<YNode> Items = [];
}

public static class YNodeExtensions
{
    /// <summary>構造が同じか。マップのキーの順は問わない（読み書きの往復の検査用）。</summary>
    public static bool StructurallyEquals(this YNode a, YNode b)
    {
        switch (a)
        {
            case YScalar x when b is YScalar y:
                return x.Kind == y.Kind && x.Text == y.Text && x.Int == y.Int && x.Float.Equals(y.Float) && x.Bool == y.Bool;
            case YSeq s when b is YSeq t:
                return s.Items.Count == t.Items.Count && s.Items.Zip(t.Items).All(p => p.First.StructurallyEquals(p.Second));
            case YMap m when b is YMap n:
                return m.Entries.Count == n.Entries.Count
                    && m.Entries.All(e => n.Get(e.Key) is { } other && e.Value.StructurallyEquals(other));
            default:
                return false;
        }
    }
}
