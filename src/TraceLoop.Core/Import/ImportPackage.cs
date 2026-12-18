using System.Text.RegularExpressions;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Import;

// 取り込みファイル（traceloop-import/1。spec 04 §4.7）。業務の PC で別の Claude（や人）が、プロジェクトの解析結果・手作業の整理（開発タスク・影響個所）を
// この形のファイル 1 つにまとめ、`trace import` で検査して台帳に取り込む。書くのは「下書き」: 取り込んだ記録は履歴の cause が「取り込み」になる。

public sealed record ImpDoc(string File, string? Section);

/// <summary>影響個所 1 つ。<c>Hint</c> は人が読む記号名（<c>Class.Method</c>）。Roslyn の記号 ID ではないので、台帳には <c>locator</c> として入れる（照合に使わない）。</summary>
public sealed record ImpTarget(string? Root, string File, AnchorKind Kind, string? Hint);

public sealed record ImpFeature(string Key, string Name, string? Summary, IReadOnlyList<string> Files, IReadOnlyList<ImpDoc> Docs, string? Notes, int Line)
{
    /// <summary>範囲から除くパス（<c>files</c> と同じ形。任意）。</summary>
    public IReadOnlyList<string> Exclude { get; init; } = [];
}

public sealed record ImpItem(string Key, ItemKind Kind, string Summary, string? Feature, ItemStatus Status, string? Reason, ImpTarget? Target, ImpDoc? Document, string? Notes, int Line)
{
    /// <summary>状態を「整理済み」と書いた（J）。<see cref="Status"/> は確認済みになり、確認方法は「整理」（動作は確認していない）。</summary>
    public bool Cleaned { get; init; }
}

public sealed record ImpChange(string Key, string Title, string? Background, IReadOnlyList<string> Refs, CrStatus? Status, IReadOnlyList<string> Features,
    IReadOnlyList<string> Questions, IReadOnlyList<ImpItem> Items, string? Notes, int Line);

public sealed record ImpQuestion(string Key, string Title, string? Question, string? AskedBy, IReadOnlyList<string> Features, string? Notes, int Line);

public sealed record ImpMeta(string? By, string? At, IReadOnlyList<string> Sources);

public sealed record ImportPackage(string Root, ImpMeta? Meta, IReadOnlyList<ImpFeature> Features, IReadOnlyList<ImpChange> Changes, IReadOnlyList<ImpQuestion> Questions);

/// <summary>取り込みファイルを読む。書式の誤りは行番号つきの <see cref="Diag"/>（E_SCHEMA）に積み、1 件でもあれば null を返す。</summary>
public static class ImportPackageReader
{
    public const string FormatId = "traceloop-import/1";
    public static readonly Regex KeyForm = new(@"^[A-Za-z0-9][A-Za-z0-9._\-]{0,63}$", RegexOptions.Compiled);

    public static ImportPackage? Read(YNode node, string file, List<Diag> d)
    {
        var r = YReader.Root(node, file, d);
        if (!r.Valid) return null;
        var format = r.Str("format", true);
        if (format is not null && format != FormatId)
            r.Fail("format", format.StartsWith("traceloop-import/", StringComparison.Ordinal) ? $"この版のツールが読めるのは {FormatId} だけです（{format}）" : $"format は \"{FormatId}\" にしてください");
        var root = r.Str("root", true);
        ImpMeta? meta = null;
        if (r.Map("generated") is { } g)
        {
            var by = g.Str("by");
            var at = g.Str("at");
            var sources = g.StrList("sources");
            g.Done();
            meta = new ImpMeta(by, at, sources);
        }
        var features = r.MapList("features").Select(ReadFeature).OfType<ImpFeature>().ToList();
        var changes = r.MapList("changes").Select(ReadChange).OfType<ImpChange>().ToList();
        var questions = r.MapList("questions").Select(ReadQuestion).OfType<ImpQuestion>().ToList();
        r.Done();
        return r.Errors > 0 || root is null ? null : new ImportPackage(root, meta, features, changes, questions);
    }

    /// <summary>ファイルのバイト列から読む（UTF-8。YAML の誤りは行番号つきの E_YAML）。CLI と画面で共通。</summary>
    public static ImportPackage? ReadBytes(byte[] bytes, string file, List<Diag> d)
    {
        try { return Read(YamlCodec.Parse(YamlCodec.ToText(bytes)), file, d); }
        catch (YamlSyntaxException e) { d.Add(new Diag(Severity.Error, "E_YAML", file, "", e.Line, e.Message)); return null; }
    }

    /// <summary>root からの相対パス（<c>/</c> 区切り）に整える。絶対パス・<c>..</c> は誤り。末尾が <c>/</c> のものはフォルダ。</summary>
    public static string? NormalizePath(string raw, out string? problem)
    {
        problem = null;
        var s = raw.Trim().Replace('\\', '/');
        while (s.StartsWith("./", StringComparison.Ordinal)) s = s[2..];
        if (s.Length == 0) { problem = "パスが空です"; return null; }
        if (s.StartsWith('/') || Regex.IsMatch(s, @"^[A-Za-z]:")) { problem = "root からの相対パスで書いてください（絶対パスは使えません）"; return null; }
        if (s.Split('/').Contains("..")) { problem = "'..' は使えません（root の中のパスだけ）"; return null; }
        return s;
    }

    static string? Path(YReader r, string key, bool required = false)
    {
        var raw = r.Str(key, required);
        if (raw is null) return null;
        var p = NormalizePath(raw, out var problem);
        if (p is null) r.Fail(key, problem!);
        return p;
    }

    static string? KeyOf(YReader r)
    {
        var k = r.Str("key", true);
        if (k is not null && !KeyForm.IsMatch(k)) { r.Fail("key", "key は英数字・「.」「_」「-」だけ、64 文字までで書いてください（例 login-1）"); return null; }
        return k;
    }

    static ImpDoc? ReadDoc(YReader? r)
    {
        if (r is null) return null;
        var file = Path(r, "file", true);
        var section = r.Str("section");
        r.Done();
        return file is null ? null : new ImpDoc(file, section);
    }

    static ImpFeature? ReadFeature(YReader r)
    {
        var line = r.Line;
        var key = KeyOf(r);
        var name = r.Str("name", true);
        var summary = r.Str("summary", allowEmpty: true);
        var files = new List<string>();
        foreach (var f in r.StrList("files"))
        {
            var p = NormalizePath(f, out var problem);
            if (p is null) r.Fail("files", $"{problem}（{f}）"); else files.Add(p);
        }
        var exclude = new List<string>();
        foreach (var f in r.StrList("exclude"))
        {
            var p = NormalizePath(f, out var problem);
            if (p is null) r.Fail("exclude", $"{problem}（{f}）"); else exclude.Add(p);
        }
        var docs = r.MapList("docs").Select(ReadDoc).OfType<ImpDoc>().ToList();
        var notes = r.Str("notes", allowEmpty: true);
        r.Done();
        return key is null || name is null ? null : new ImpFeature(key, name, summary, files, docs, notes, line) { Exclude = exclude };
    }

    static ImpTarget? ReadTarget(YReader? r)
    {
        if (r is null) return null;
        var root = r.Str("root");
        var file = Path(r, "file", true);
        var kind = r.Enum<AnchorKind>("kind");
        var hint = r.Str("hint");
        r.Done();
        return file is null ? null : new ImpTarget(root, file, kind ?? (file.EndsWith('/') ? AnchorKind.Other : AnchorKind.File), hint);
    }

    static ImpItem? ReadItem(YReader r)
    {
        var line = r.Line;
        var key = KeyOf(r);
        var kind = r.Enum<ItemKind>("kind");
        var summary = r.Str("summary", true);
        var feature = r.Str("feature");
        var statusText = r.Str("status");
        ItemStatus? status = null;
        var cleaned = false;
        if (statusText is not null)
        {
            if (statusText == "整理済み") { status = ItemStatus.Verified; cleaned = true; }
            else if (Jp.TryParse<ItemStatus>(statusText, out var parsed)) status = parsed;
            else r.Fail("status", $"状態の語が正しくありません（{statusText}）。未着手 / 実装済み / テスト済み / 整理済み / 対象外");
        }
        var reason = r.Str("reason");
        var target = ReadTarget(r.Map("target"));
        var doc = ReadDoc(r.Map("document"));
        var notes = r.Str("notes", allowEmpty: true);
        r.Done();
        return key is null || summary is null ? null : new ImpItem(key, kind ?? ItemKind.Change, summary, feature, status ?? ItemStatus.NotStarted, reason, target, doc, notes, line) { Cleaned = cleaned };
    }

    static ImpChange? ReadChange(YReader r)
    {
        var line = r.Line;
        var key = KeyOf(r);
        var title = r.Str("title", true);
        var background = r.Str("background", allowEmpty: true);
        var refs = r.StrList("refs");
        var status = r.Enum<CrStatus>("status");
        var features = r.StrList("features");
        var questions = r.StrList("questions");
        var items = r.MapList("items").Select(ReadItem).OfType<ImpItem>().ToList();
        var notes = r.Str("notes", allowEmpty: true);
        r.Done();
        return key is null || title is null ? null : new ImpChange(key, title, background, refs, status, features, questions, items, notes, line);
    }

    static ImpQuestion? ReadQuestion(YReader r)
    {
        var line = r.Line;
        var key = KeyOf(r);
        var title = r.Str("title", true);
        var question = r.Str("question", allowEmpty: true);
        var askedBy = r.Str("asked_by");
        var features = r.StrList("features");
        var notes = r.Str("notes", allowEmpty: true);
        r.Done();
        return key is null || title is null ? null : new ImpQuestion(key, title, question, askedBy, features, notes, line);
    }
}
