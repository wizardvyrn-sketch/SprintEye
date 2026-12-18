using System.Text.RegularExpressions;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>
/// 1 つのマップを、スキーマ（spec 03 §3.6）の規則どおりに読む補助。違反は例外にせず <see cref="Diag"/> に積み、読める分は読む。
/// 最後に <see cref="Done"/> を呼ぶと、読まなかったキーを「未知の項目」として報告する（タイプミスの検出）。
/// </summary>
public sealed class YReader
{
    sealed class Shared { public int Errors; }

    readonly YMap? _map;
    readonly string _file, _path;
    readonly List<Diag> _diags;
    readonly Shared _shared;
    readonly HashSet<string> _used = [];

    YReader(YMap? map, string file, string path, List<Diag> diags, Shared shared)
    {
        _map = map; _file = file; _path = path; _diags = diags; _shared = shared;
    }

    public static YReader Root(YNode node, string file, List<Diag> diags)
    {
        var shared = new Shared();
        var r = new YReader(node as YMap, file, "", diags, shared);
        if (node is not YMap) r.Err("", node.Line, "ファイル全体が「キー: 値」の形になっていません");
        return r;
    }

    public bool Valid => _map is not null;
    /// <summary>このファイルを読む間に積んだエラーの数（子の読み取りも含む）。</summary>
    public int Errors => _shared.Errors;
    public int Line => _map?.Line ?? 0;

    string P(string key) => _path.Length == 0 ? key : _path + "." + key;

    void Err(string path, int line, string message)
    {
        _shared.Errors++;
        _diags.Add(new Diag(Severity.Error, "E_SCHEMA", _file, path, line, message));
    }

    public void Fail(string key, string message) => Err(P(key), _map?.Entries.FirstOrDefault(e => e.Key == key)?.Line ?? Line, message);

    YEntry? Take(string key)
    {
        _used.Add(key);
        return _map?.Entries.FirstOrDefault(e => e.Key == key);
    }

    public bool Has(string key) => _map?.Has(key) == true;

    void Missing(string key) => Err(P(key), Line, $"必須の項目 '{key}' がありません");

    const string QuoteHint = "（数値・日付・true/false に見える値も \"31\" のように引用符で囲みます）";

    public string? Str(string key, bool required = false, Regex? pattern = null, string? form = null, bool allowEmpty = false, bool nullable = false)
    {
        var e = Take(key);
        if (e is null) { if (required) Missing(key); return null; }
        if (e.Value is YScalar { Kind: YKind.Null })
        {
            if (!nullable) Err(P(key), e.Line, $"'{key}' が空です");
            return null;
        }
        if (e.Value is not YScalar { Kind: YKind.Str } s)
        {
            Err(P(key), e.Line, $"'{key}' は文字列で書いてください{QuoteHint}");
            return null;
        }
        var text = s.Text ?? "";
        if (!allowEmpty && text.Length == 0) { Err(P(key), e.Line, $"'{key}' が空文字です"); return null; }
        if (pattern is not null && !pattern.IsMatch(text)) { Err(P(key), e.Line, $"'{key}' の形が正しくありません{(form is null ? "" : $"（例 {form}）")}"); return null; }
        return text;
    }

    public long? Int(string key, bool required = false, long min = long.MinValue)
    {
        var e = Take(key);
        if (e is null) { if (required) Missing(key); return null; }
        if (e.Value is not YScalar { Kind: YKind.Int } n) { Err(P(key), e.Line, $"'{key}' は整数で書いてください"); return null; }
        if (n.Int < min) { Err(P(key), e.Line, $"'{key}' は {min} 以上にしてください"); return null; }
        return n.Int;
    }

    public bool? Bool(string key, bool required = false)
    {
        var e = Take(key);
        if (e is null) { if (required) Missing(key); return null; }
        if (e.Value is not YScalar { Kind: YKind.Bool } b) { Err(P(key), e.Line, $"'{key}' は true か false で書いてください"); return null; }
        return b.Bool;
    }

    public T? Enum<T>(string key, bool required = false) where T : struct, Enum
    {
        var s = Str(key, required);
        if (s is null) return null;
        if (Jp.TryParse<T>(s, out var v)) return v;
        Err(P(key), _map?.Entries.FirstOrDefault(e => e.Key == key)?.Line ?? Line, $"'{key}' の値 '{s}' は使えません（使える値: {string.Join("／", Jp.Names<T>())}）");
        return null;
    }

    public YReader? Map(string key, bool required = false)
    {
        var e = Take(key);
        if (e is null) { if (required) Missing(key); return null; }
        if (e.Value is not YMap m) { Err(P(key), e.Line, $"'{key}' は「キー: 値」の形で書いてください"); return null; }
        return new YReader(m, _file, P(key), _diags, _shared);
    }

    public List<YReader> MapList(string key, bool required = false)
    {
        var res = new List<YReader>();
        var e = Take(key);
        if (e is null) { if (required) Missing(key); return res; }
        if (e.Value is not YSeq s) { Err(P(key), e.Line, $"'{key}' は配列で書いてください"); return res; }
        for (int i = 0; i < s.Items.Count; i++)
        {
            if (s.Items[i] is YMap m) res.Add(new YReader(m, _file, $"{P(key)}[{i}]", _diags, _shared));
            else Err($"{P(key)}[{i}]", s.Items[i].Line, "「キー: 値」の形で書いてください");
        }
        return res;
    }

    public List<string> StrList(string key, Regex? pattern = null, string? form = null)
    {
        var res = new List<string>();
        var e = Take(key);
        if (e is null) return res;
        if (e.Value is not YSeq s) { Err(P(key), e.Line, $"'{key}' は配列で書いてください"); return res; }
        for (int i = 0; i < s.Items.Count; i++)
        {
            if (s.Items[i] is not YScalar { Kind: YKind.Str } sc || string.IsNullOrEmpty(sc.Text))
            { Err($"{P(key)}[{i}]", s.Items[i].Line, $"文字列で書いてください{QuoteHint}"); continue; }
            if (pattern is not null && !pattern.IsMatch(sc.Text)) { Err($"{P(key)}[{i}]", s.Items[i].Line, $"形が正しくありません{(form is null ? "" : $"（例 {form}）")}"); continue; }
            res.Add(sc.Text);
        }
        return res;
    }

    /// <summary>読み方を呼び出し側が決める項目（そのまま保持する木）。</summary>
    public YNode? Raw(string key) => Take(key)?.Value;

    /// <summary>マップの値の組（キーが可変の項目。counters など）。</summary>
    public IReadOnlyList<YEntry> Entries(string key)
    {
        var e = Take(key);
        if (e is null) return [];
        if (e.Value is not YMap m) { Err(P(key), e.Line, $"'{key}' は「キー: 値」の形で書いてください"); return []; }
        return m.Entries;
    }

    public void Error(string key, int line, string message) => Err(P(key), line, message);

    /// <summary>読まなかったキー（書き間違い）を報告する。</summary>
    public void Done()
    {
        if (_map is null) return;
        foreach (var e in _map.Entries)
            if (!_used.Contains(e.Key))
                Err(P(e.Key), e.Line, $"未知の項目 '{e.Key}' です（書き間違いでないか確認してください）");
    }
}
