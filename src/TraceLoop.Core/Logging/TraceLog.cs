using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TraceLoop.Core.Logging;

/// <summary>1 つのイベントの項目を書く口。値は型付き（<see cref="LogTypes"/>）か数値・真偽・列挙だけで、自由な文字列を書く口は無い（spec 08 §8.1.3）。</summary>
public sealed class LogWriter
{
    internal static readonly Regex VersionForm = new(@"^[0-9][0-9A-Za-z.+-]{0,31}$", RegexOptions.Compiled);
    static readonly Regex KeyForm = new(@"^[a-z][a-z0-9_]{0,31}$", RegexOptions.Compiled);
    const int MaxIdsListed = 20;

    readonly Utf8JsonWriter _w;
    internal LogWriter(Utf8JsonWriter w) => _w = w;

    static string Snake(string pascal) => Regex.Replace(pascal, "(?<!^)([A-Z])", "_$1").ToLowerInvariant();

    public void Count(string key, long v) { _w.WriteNumber(key, v); }
    public void Ms(string key, long v) { _w.WriteNumber(key, v); }
    public void Bool(string key, bool v) { _w.WriteBoolean(key, v); }
    public void Enum<T>(string key, T v) where T : struct, Enum { _w.WriteString(key, Snake(v.ToString())); }
    public void Id(string key, LogId v) { _w.WriteString(key, v.Value); }
    public void Code(string key, LogCode v) { _w.WriteString(key, v.Value); }
    public void FileName(string key, LogFileName v) { _w.WriteString(key, v.Value); }
    public void Hash(string key, LogHash v) { _w.WriteString(key, v.Value); }
    public void Ref(string key, LogRef v) { _w.WriteString(key, v.Value); }
    public void TypeName(string key, LogTypeName v) { _w.WriteString(key, v.Value); }
    public void RootName(string key, LogRootName v) { _w.WriteString(key, v.Value); }

    /// <summary>版の文字列など、形を固定した短い文字列（形に合わなければ例外）。</summary>
    public void Text(string key, string v, Regex form)
    {
        if (!form.IsMatch(v)) throw new ArgumentException($"{key} の形が決められた形ではありません");
        _w.WriteString(key, v);
    }

    /// <summary>ID の一覧。多いとき（20 件超）は件数だけ。</summary>
    public void Ids(string key, IReadOnlyList<LogId> ids)
    {
        _w.WriteNumber(key + "_n", ids.Count);
        if (ids.Count == 0 || ids.Count > MaxIdsListed) return;
        _w.WriteStartArray(key);
        foreach (var i in ids) _w.WriteStringValue(i.Value);
        _w.WriteEndArray();
    }

    /// <summary>検査の指摘の種類ごとの件数。種類は閉じた一覧だけ。</summary>
    public void RuleCounts(string key, IReadOnlyDictionary<string, long> counts)
    {
        _w.WriteStartObject(key);
        foreach (var (rule, n) in counts.OrderBy(c => c.Key, StringComparer.Ordinal)) _w.WriteNumber(LogRule.From(rule).Value, n);
        _w.WriteEndObject();
    }

    /// <summary>項目名ごとの真偽（コードで決めた名前だけ。形を検査する）。</summary>
    public void BoolMap(string key, IReadOnlyDictionary<string, bool> map)
    {
        _w.WriteStartObject(key);
        foreach (var (k, v) in map)
        {
            if (!KeyForm.IsMatch(k)) throw new ArgumentException("項目名の形が正しくありません");
            _w.WriteBoolean(k, v);
        }
        _w.WriteEndObject();
    }
}

/// <summary>
/// JSONL のログ（spec 08 §8.1）。置き場所は台帳の外の <c>logs/</c>、日ごとに <c>trace-YYYYMMDD.jsonl</c>。
/// 起動時に 14 日より古いもの、または合計 50 MB を超える分を古い順に削除する [仮案-33]。
/// 共通の項目: <c>t</c>・<c>ev</c>・<c>lvl</c>・<c>src</c>・<c>run</c>・<c>req</c>・<c>op</c>。
/// </summary>
public sealed class TraceLog
{
    public const int KeepDays = 14;
    public const long MaxTotalBytes = 50L * 1024 * 1024;

    static readonly JsonWriterOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = false };

    readonly string? _dir;
    readonly TimeProvider _clock;
    readonly LogSource _src;
    int _reqSeq;

    /// <summary>出力しないログ（テスト・無効の設定）。</summary>
    public static TraceLog Off { get; } = new(null, TimeProvider.System, LogSource.Cli, "00000000");

    public TraceLog(string? dir, TimeProvider clock, LogSource src, string? runId = null)
    {
        _dir = dir; _clock = clock; _src = src;
        RunId = runId ?? Guid.NewGuid().ToString("N")[..8];
    }

    /// <summary>プロセスの起動ごとの ID（16 進 8 桁）。</summary>
    public string RunId { get; }
    /// <summary>いまの要求の ID。CLI は <c>cli-&lt;run&gt;-&lt;連番&gt;</c>。1 つの操作に由来する全イベントが同じ値を持つ。</summary>
    public string? Req { get; private set; }
    public bool Enabled => _dir is not null;
    public string? Dir => _dir;

    public static string DefaultDir(string? localAppData = null) =>
        Path.Combine(localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TraceLoop", "logs");

    /// <summary>新しい要求を始める（以降のイベントに同じ req が付く）。</summary>
    public string BeginRequest()
    {
        Req = $"cli-{RunId}-{++_reqSeq}";
        return Req;
    }

    public void Write(LogEvent e)
    {
        if (_dir is null) return;
        if (!LogEvent.Catalog.Contains(e.Ev)) throw new InvalidOperationException($"一覧にないイベントは書けません: {e.Ev}");
        var now = _clock.GetLocalNow();
        using var ms = new MemoryStream();
        using (var jw = new Utf8JsonWriter(ms, JsonOptions))
        {
            jw.WriteStartObject();
            jw.WriteString("t", now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz"));
            jw.WriteString("ev", e.Ev);
            jw.WriteString("lvl", e.Level.ToString().ToLowerInvariant());
            jw.WriteString("src", _src.ToString().ToLowerInvariant());
            jw.WriteString("run", RunId);
            if ((e.ReqOverride ?? Req) is { } rq) jw.WriteString("req", rq);
            if (e.Op is { } op)
            {
                if (!Regex.IsMatch(op, "^[0-9a-f]{8}$")) throw new ArgumentException("op の形が正しくありません");
                jw.WriteString("op", op);
            }
            e.Fields(new LogWriter(jw));
            jw.WriteEndObject();
        }
        ms.WriteByte((byte)'\n');
        try
        {
            Directory.CreateDirectory(_dir);
            // 複数のプロセスが同じ日のファイルに書くので、短いロックで直列化する（.NET の追記はプロセス間では原子的でなく、行が途中で上書きされる）
            using var gate = AcquireGate(_dir);
            using var fs = new FileStream(Path.Combine(_dir, $"trace-{now:yyyyMMdd}.jsonl"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            fs.Write(ms.GetBuffer(), 0, (int)ms.Length);
        }
        catch (IOException) { /* ログが書けなくても本来の処理は止めない */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>書き込みの順番待ちのためのロック（OS のファイルロック。プロセスが落ちれば自動で解放される）。2 秒待てなければロックなしで書く（ログのために止まらない）。</summary>
    static FileStream? AcquireGate(string dir)
    {
        var path = Path.Combine(dir, "write.lock");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 2000)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { Thread.Sleep(2); }
            catch (UnauthorizedAccessException) { return null; }
        }
        return null;
    }

    /// <summary>古いログの削除（14 日超、または合計 50 MB 超を古い順に）。起動時に 1 回。削除した件数を返す。</summary>
    public int Cleanup()
    {
        if (_dir is null || !Directory.Exists(_dir)) return 0;
        var files = new DirectoryInfo(_dir).EnumerateFiles("trace-*.jsonl").OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
        var cutoff = _clock.GetLocalNow().AddDays(-KeepDays).DateTime;
        int removed = 0;
        foreach (var f in files.ToList())
            if (LogDate(f.Name) is { } d && d < cutoff.Date) { TryDelete(f); files.Remove(f); removed++; }
        long total = files.Sum(f => f.Length);
        while (total > MaxTotalBytes && files.Count > 1)   // 今日の分は残す
        {
            total -= files[0].Length; TryDelete(files[0]); files.RemoveAt(0); removed++;
        }
        return removed;
    }

    static DateTime? LogDate(string name) =>
        DateTime.TryParseExact(name.AsSpan(6, 8), "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    static void TryDelete(FileInfo f) { try { f.Delete(); } catch (IOException) { } }

    /// <summary>
    /// ログの行を読む。他のプロセスが追記している最中でも、書く側を妨げない共有で開く（一般的な ReadAllLines は共有が狭く、
    /// 読んでいる間に書く側の開きが失敗して、ログの行が失われる）。
    /// </summary>
    public static IReadOnlyList<string> ReadLinesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs, Encoding.UTF8);
        var res = new List<string>();
        for (string? line; (line = sr.ReadLine()) is not null;) res.Add(line);
        return res;
    }

    /// <summary>直近のログの行（診断の同梱用）。新しい日から遡って最大 max 行。</summary>
    public IReadOnlyList<string> Recent(int max)
    {
        if (_dir is null || !Directory.Exists(_dir)) return [];
        var lines = new List<string>();
        foreach (var f in new DirectoryInfo(_dir).EnumerateFiles("trace-*.jsonl").OrderByDescending(f => f.Name, StringComparer.Ordinal))
        {
            var content = ReadLinesShared(f.FullName);
            lines.InsertRange(0, content);
            if (lines.Count >= max) break;
        }
        return lines.Count > max ? lines[^max..] : lines;
    }
}
