using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>書き出すマップを、呼び出した順（＝正規のキー順。spec 03 §3.6.2）に組み立てる。空の項目は書かない。</summary>
public sealed class YBuilder
{
    readonly YMap _map = new();

    public YBuilder Str(string key, string? value)
    {
        if (!string.IsNullOrEmpty(value)) _map.Add(key, YScalar.Str(value));
        return this;
    }

    /// <summary>値が null でも書く項目（履歴の from など）。</summary>
    public YBuilder StrOrNull(string key, string? value)
    {
        _map.Add(key, value is null ? YScalar.Null() : YScalar.Str(value));
        return this;
    }

    public YBuilder Int(string key, long? value)
    {
        if (value is { } v) _map.Add(key, YScalar.Num(v));
        return this;
    }

    public YBuilder Bool(string key, bool? value)
    {
        if (value is { } v) _map.Add(key, YScalar.Flag(v));
        return this;
    }

    public YBuilder Enum<T>(string key, T? value) where T : struct, Enum
    {
        if (value is { } v) _map.Add(key, YScalar.Str(Jp.Name(v)));
        return this;
    }

    public YBuilder Enum<T>(string key, T value) where T : struct, Enum
    {
        _map.Add(key, YScalar.Str(Jp.Name(value)));
        return this;
    }

    public YBuilder Node(string key, YNode? node)
    {
        if (node is not null) _map.Add(key, node);
        return this;
    }

    public YBuilder StrList(string key, IEnumerable<string> items)
    {
        var seq = new YSeq();
        foreach (var s in items) seq.Items.Add(YScalar.Str(s));
        if (seq.Items.Count > 0) _map.Add(key, seq);
        return this;
    }

    public YBuilder List<T>(string key, IEnumerable<T> items, Func<T, YNode> write)
    {
        var seq = new YSeq();
        foreach (var i in items) seq.Items.Add(write(i));
        if (seq.Items.Count > 0) _map.Add(key, seq);
        return this;
    }

    public YMap Build() => _map;
}
