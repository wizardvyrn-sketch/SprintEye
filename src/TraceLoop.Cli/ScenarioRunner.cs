using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TraceLoop.Core.Index;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Cli;

public sealed record StepResult(int Line, string Text, bool Ok, string? Detail);

public sealed record ScenarioResult(string File, bool Passed, IReadOnlyList<StepResult> Steps, IReadOnlyList<string> LogLines);

sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("scenario", now.Offset, "scenario", "scenario");
}

/// <summary>
/// 台帳操作のシナリオ（spec 08 §8.2.1）。1 行 1 ステップ。コマンドは <c>trace</c> のサブコマンドそのもの（<c>key=value</c> は <c>--key value</c>）で、
/// CLI と同じ経路（<see cref="TraceApp"/>）を通る。全シナリオの末尾で ①検査の違反が無い ②ログに記録の中身（題名・本文など）が出ていない（漏れ検査）を自動で確かめる。
/// <code>
/// fixture samples/ledger-focuscoach     # 台帳のフィクスチャを一時フォルダへ複写して台帳にする
/// clock 2026-11-08T10:00:00+09:00       # 日時・ID の年月を固定
/// as sample-user                            # 更新者
/// cr new "題名" from=F2611_001          # trace cr new "題名" --from F2611_001
/// !cr new "x" from=F2611_099 code=E_BAD_REQUEST   # 拒否を期待（エラーコードも）
/// inject crash_at=committed             # 次の 1 コマンドを、その停止点で落とす（lock_holder=&lt;名前&gt; も可）
/// expect yaml.C2611_002.status == 起票
/// expect log.count ev=ledger.op == 1
/// </code>
/// </summary>
public static class ScenarioRunner
{
    static readonly string[] Ops = ["==", "!=", ">=", "<=", ">", "<", "~="];
    static readonly string[] FreeTextKeys = ["title", "background", "summary", "statement", "question", "answer", "notes", "name", "pros", "cons", "note", "reason", "why", "rejected_reason", "retired_reason", "withdrawn_reason", "locator"];

    sealed record Token(string Text, bool Quoted);

    static List<Token> Tokenize(string line)
    {
        var res = new List<Token>();
        var sb = new StringBuilder();
        bool inQuote = false, quoted = false, any = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuote)
            {
                if (ch == '"') inQuote = false; else sb.Append(ch);
            }
            else if (ch == '"') { inQuote = true; quoted = true; any = true; }
            else if (ch == '#') break;
            else if (char.IsWhiteSpace(ch)) { if (any) { res.Add(new Token(sb.ToString(), quoted)); sb.Clear(); quoted = any = false; } }
            else { sb.Append(ch); any = true; }
        }
        if (any) res.Add(new Token(sb.ToString(), quoted));
        return res;
    }

    // ---------------------------------------------------------------------------------------------- 実行

    internal static async Task<int> RunCommandAsync(string file, CmdCtx c)
    {
        var path = Path.GetFullPath(file, c.Cwd);
        if (!File.Exists(path)) { c.Err.WriteLine($"E_BAD_REQUEST: シナリオのファイルがありません: {path}"); return TraceApp.Usage; }
        var r = await RunAsync(path);
        foreach (var s in r.Steps) c.Out.WriteLine($"{(s.Ok ? "OK" : "NG")}  {s.Line,3}: {s.Text}{(s.Detail is null ? "" : $"\n        → {s.Detail}")}");
        c.Out.WriteLine(r.Passed ? $"シナリオ合格（{r.Steps.Count} ステップ）: {Path.GetFileName(path)}" : $"シナリオ失敗: {Path.GetFileName(path)}（{r.Steps.Count(s => !s.Ok)} ステップ）");
        return r.Passed ? TraceApp.Ok : TraceApp.CheckFailed;
    }

    /// <summary>テストから呼べる純関数の入口。結果（失敗した行を含む）とログの行を返す。</summary>
    public static async Task<ScenarioResult> RunAsync(string scenarioPath, string? repoRoot = null)
    {
        var st = new State(Path.GetFullPath(scenarioPath), repoRoot);
        try
        {
            var lines = File.ReadAllLines(st.File, new UTF8Encoding(false));
            for (int i = 0; i < lines.Length; i++)
            {
                var toks = Tokenize(lines[i]);
                if (toks.Count == 0) continue;
                var ok = await Step(st, i + 1, lines[i].Trim(), toks);
                if (!ok && st.StopOnFail) break;
            }
            if (st.Steps.All(s => s.Ok)) AutoChecks(st);
        }
        finally
        {
            st.Dispose();
        }
        return new ScenarioResult(st.File, st.Steps.All(s => s.Ok), st.Steps, st.FinalLog);
    }

    sealed class State : IDisposable
    {
        public readonly string File;
        public readonly string RepoRoot;
        public string? Dir;
        public readonly string Work = Path.Combine(Path.GetTempPath(), "traceloop-scn-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly string LogDir;
        public readonly FixedTimeProvider Clock = new(new DateTimeOffset(2026, 11, 7, 9, 0, 0, TimeSpan.FromHours(9)));
        public string User = "scenario";
        public bool AllowViolations, StopOnFail = true;
        public int Exit; public string Out = "", Err = "";
        public string? InjectCrash, InjectLock;
        public bool InjectStale;
        public Dictionary<string, string> FixtureHash = [];
        /// <summary>root の名前 → ソースの場所（<c>source</c> で複写したもの）と、複写した時点のファイルのハッシュ（<c>@名前/相対パス</c>）。元のソースが書き換わっていないことの検査に使う。</summary>
        public readonly Dictionary<string, string> Sources = [];
        public readonly Dictionary<string, string> SourceHash = [];
        public readonly HashSet<string> Markers = new(StringComparer.Ordinal);
        public readonly List<StepResult> Steps = [];
        public List<string> FinalLog = [];

        public State(string file, string? repoRoot)
        {
            File = file;
            RepoRoot = repoRoot ?? FindRepoRoot(file);
            LogDir = Path.Combine(Work, "logs");
            Directory.CreateDirectory(LogDir);
        }

        public void Dispose()
        {
            FinalLog = ReadLog(this);
            try { Directory.Delete(Work, true); } catch (IOException) { }
        }
    }

    static string FindRepoRoot(string start)
    {
        for (var d = new DirectoryInfo(Path.GetDirectoryName(start)!); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "samples"))) return d.FullName;
        return Path.GetDirectoryName(start)!;
    }

    static List<string> ReadLog(State st) =>
        Directory.Exists(st.LogDir) ? [.. Directory.EnumerateFiles(st.LogDir, "trace-*.jsonl").Order(StringComparer.Ordinal).SelectMany(f => TraceLoop.Core.Logging.TraceLog.ReadLinesShared(f))] : [];

    static bool Record(State st, int line, string text, bool ok, string? detail = null)
    {
        st.Steps.Add(new StepResult(line, text, ok, detail));
        return ok;
    }

    static async Task<bool> Step(State st, int line, string text, List<Token> toks)
    {
        var head = toks[0].Text;
        bool negate = head.StartsWith('!') && !toks[0].Quoted;
        if (negate) { toks[0] = new Token(head[1..], false); if (toks[0].Text.Length == 0) toks.RemoveAt(0); head = toks[0].Text; }

        switch (head)
        {
            case "fixture": return Record(st, line, text, Fixture(st, toks), null) || Fail(st);
            case "clock":
                return DateTimeOffset.TryParse(toks.ElementAtOrDefault(1)?.Text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                    ? Record(st, line, text, true, null) && Set(() => st.Clock.Now = t)
                    : Fail(st, Record(st, line, text, false, "日時の形が正しくありません（例 2026-11-08T10:00:00+09:00）"));
            case "as": st.User = toks.ElementAtOrDefault(1)?.Text ?? st.User; return Record(st, line, text, true);
            case "allow-violations": st.AllowViolations = true; return Record(st, line, text, true);
            case "source": return Source(st, line, text, toks);
            case "stage": return Stage(st, line, text, toks);
            case "replace": return Replace(st, line, text, toks);
            case "inject": return Inject(st, line, text, toks);
            case "expect": return Expect(st, line, text, toks);
            default: return await Command(st, line, text, toks, negate);
        }
    }

    static bool Set(Action a) { a(); return true; }
    static bool Fail(State st, bool _ = false) => false;

    // ---- fixture ----
    static bool Fixture(State st, List<Token> toks)
    {
        var rel = toks.ElementAtOrDefault(1)?.Text;
        if (rel is null) { st.Steps.Add(new StepResult(0, "fixture", false, "フォルダを指定してください")); return false; }
        var src = new[] { Path.Combine(Path.GetDirectoryName(st.File)!, rel), Path.Combine(st.RepoRoot, rel) }.FirstOrDefault(Directory.Exists);
        if (src is null) { st.Steps.Add(new StepResult(0, $"fixture {rel}", false, "フィクスチャのフォルダが見つかりません")); return false; }
        st.Dir = Path.Combine(st.Work, "ledger");
        CopyDir(src, st.Dir);
        foreach (var f in Directory.EnumerateFiles(st.Dir, "*", SearchOption.AllDirectories))
            st.FixtureHash[Path.GetRelativePath(st.Dir, f).Replace('\\', '/')] = LedgerFileStore.HashOf(System.IO.File.ReadAllBytes(f));
        return true;
    }

    static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.EnumerateFiles(src)) { if (Path.GetFileName(f) is ".lock" or ".lock.info") continue; System.IO.File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true); }
        foreach (var d in Directory.EnumerateDirectories(src)) { if (Path.GetFileName(d) is "bin" or "obj" or "journal" or "backup" or "cache") continue; CopyDir(d, Path.Combine(dst, Path.GetFileName(d))); }
    }

    // ---- source <root 名> <フォルダ> ----
    /// <summary>ソースのフォルダを一時の場所へ複写し、その root のパスとして local.yml に書く（`trace scan --reverse` が読む）。</summary>
    // ---- stage <ファイル> ----
    /// <summary>リポジトリのファイル（Q&amp;A 表・取り込み設定など）を、台帳のフォルダへ複写する。元のファイルを読むだけで書き換えないことの検査に使う（`file.unchanged <名前>`）。</summary>
    static bool Stage(State st, int line, string text, List<Token> toks)
    {
        if (st.Dir is null) return Record(st, line, text, false, "先に fixture で台帳を用意してください");
        var rel = toks.ElementAtOrDefault(1)?.Text;
        if (rel is null) return Record(st, line, text, false, "stage <ファイル> の形で書いてください");
        var src = new[] { Path.Combine(Path.GetDirectoryName(st.File)!, rel), Path.Combine(st.RepoRoot, rel) }.FirstOrDefault(System.IO.File.Exists);
        if (src is null) return Record(st, line, text, false, "ファイルが見つかりません");
        var name = Path.GetFileName(src);
        System.IO.File.Copy(src, Path.Combine(st.Dir, name), true);
        var hash = LedgerFileStore.HashOf(System.IO.File.ReadAllBytes(Path.Combine(st.Dir, name)));
        st.FixtureHash[name] = hash;
        st.SourceHash[name] = hash;   // 末尾の自動検査（元のファイルが書き換わっていない）にも入れる
        return Record(st, line, text, true);
    }

    static bool Source(State st, int line, string text, List<Token> toks)
    {
        if (st.Dir is null) return Record(st, line, text, false, "先に fixture で台帳を用意してください");
        var name = toks.ElementAtOrDefault(1)?.Text; var rel = toks.ElementAtOrDefault(2)?.Text;
        if (name is null || rel is null) return Record(st, line, text, false, "source <root 名> <フォルダ> の形で書いてください");
        var src = new[] { Path.Combine(Path.GetDirectoryName(st.File)!, rel), Path.Combine(st.RepoRoot, rel) }.FirstOrDefault(Directory.Exists);
        if (src is null) return Record(st, line, text, false, "ソースのフォルダが見つかりません");
        var dst = Path.Combine(st.Work, "src-" + name);
        CopyDir(src, dst);
        st.Sources[name] = dst;
        foreach (var f in Directory.EnumerateFiles(dst, "*", SearchOption.AllDirectories))
            st.SourceHash[$"@{name}/" + Path.GetRelativePath(dst, f).Replace('\\', '/')] = LedgerFileStore.HashOf(File.ReadAllBytes(f));
        var yaml = new StringBuilder("roots:\n");
        foreach (var (n, p) in st.Sources) yaml.Append($"  {n}: \"{p.Replace("\\", "\\\\")}\"\n");
        File.WriteAllText(Path.Combine(st.Dir, "local.yml"), yaml.ToString(), new UTF8Encoding(false));
        return Record(st, line, text, true);
    }

    /// <summary>replace @root/相対パス "古い文字列" "新しい文字列": ソースの文字列を置き換える（ソースを変えたあとの再解析を確かめる。置き換えは意図した変更なので、書き換わっていない検査の基準も更新する）。</summary>
    static bool Replace(State st, int line, string text, List<Token> toks)
    {
        if (toks.Count < 4 || !toks[1].Text.StartsWith('@')) return Record(st, line, text, false, "replace @root/パス \"古い\" \"新しい\" の形で書いてください");
        string path;
        try { path = PathOf(st, toks[1].Text); } catch (KeyNotFoundException e) { return Record(st, line, text, false, e.Message); }
        if (!File.Exists(path)) return Record(st, line, text, false, "ファイルがありません");
        var body = File.ReadAllText(path);
        if (!body.Contains(toks[2].Text, StringComparison.Ordinal)) return Record(st, line, text, false, "置き換える文字列が見つかりません");
        File.WriteAllText(path, body.Replace(toks[2].Text, toks[3].Text, StringComparison.Ordinal), new UTF8Encoding(false));
        st.SourceHash[toks[1].Text] = LedgerFileStore.HashOf(File.ReadAllBytes(path));
        return Record(st, line, text, true);
    }

    static string PathOf(State st, string arg)
    {
        if (!arg.StartsWith('@')) return Path.Combine(Dir(st), arg);
        var slash = arg.IndexOf('/');
        var name = slash < 0 ? arg[1..] : arg[1..slash];
        return Path.Combine(st.Sources.TryGetValue(name, out var d) ? d : throw new KeyNotFoundException($"root がありません: {name}"), slash < 0 ? "" : arg[(slash + 1)..]);
    }

    // ---- inject ----
    static bool Inject(State st, int line, string text, List<Token> toks)
    {
        var arg = toks.ElementAtOrDefault(1)?.Text ?? "";
        var kv = arg.Split('=', 2);
        switch (kv[0])
        {
            case "crash_at" when kv.Length == 2: st.InjectCrash = kv[1]; return Record(st, line, text, true);
            case "lock_holder" when kv.Length == 2: st.InjectLock = kv[1]; return Record(st, line, text, true);
            case "stale_sqlite": st.InjectStale = true; return Record(st, line, text, true);   // 次の 1 コマンドの書き込みのあと、索引を更新しない（間で落ちた状態）
            default: return Record(st, line, text, false, "注入の指定が正しくありません（crash_at=<停止点> / lock_holder=<名前>）");
        }
    }

    // ---- コマンド ----
    static async Task<bool> Command(State st, int line, string text, List<Token> toks, bool negate)
    {
        if (st.Dir is null) return Record(st, line, text, false, "先に fixture で台帳を用意してください");
        string? wantCode = null;
        var args = new List<string>();
        foreach (var tk in toks.Skip(toks[0].Text == "trace" ? 1 : 0))
        {
            if (negate && !tk.Quoted && tk.Text.StartsWith("code=", StringComparison.Ordinal)) { wantCode = tk.Text[5..]; continue; }
            var m = tk.Quoted ? null : Regex.Match(tk.Text, @"^([a-z][a-z0-9-]*)=(.*)$");
            if (m is { Success: true }) { args.Add("--" + m.Groups[1].Value); args.Add(m.Groups[2].Value); }
            else args.Add(tk.Text);
            if (tk.Quoted) st.Markers.Add(tk.Text);   // 利用者が打った文言（題名など）も、ログに出てはいけない目印にする
        }

        var env = new Dictionary<string, string?>
        {
            [LedgerLocator.EnvName] = st.Dir, [CmdCtx.UserEnv] = st.User, [CmdCtx.LogDirEnv] = st.LogDir,
            [CmdCtx.LockTimeoutEnv] = st.InjectLock is null ? "5000" : "200",
        };
        if (st.InjectStale) env[CmdCtx.IndexSwitchEnv] = "off";
        FileStream? held = null;
        if (st.InjectLock is { } host)
        {
            Directory.CreateDirectory(st.Dir);
            held = new FileStream(Path.Combine(st.Dir, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            System.IO.File.WriteAllText(Path.Combine(st.Dir, ".lock.info"), JsonSerializer.Serialize(new { user = "scenario", machine = host, pid = 1, at = st.Clock.Now.ToString("s") }));
        }
        Action<string>? hook = null;
        var crashAt = st.InjectCrash;
        if (crashAt is not null) hook = s => { if (s == crashAt) throw new SimulatedCrashException(s); };
        st.InjectCrash = st.InjectLock = null; st.InjectStale = false;   // 注入は次の 1 コマンドにだけ効く

        var o = new StringWriter(); var e = new StringWriter();
        bool crashed = false;
        try { st.Exit = await TraceApp.RunAsync([.. args], o, e, k => env.GetValueOrDefault(k), st.Dir, st.Clock, hook); }
        catch (SimulatedCrashException) { crashed = true; st.Exit = -1; }
        finally { held?.Dispose(); }
        st.Out = o.ToString(); st.Err = e.ToString();

        bool ok = negate ? st.Exit != 0 : st.Exit == 0;
        string? detail = null;
        if (!ok) detail = negate ? "拒否（終了コード 0 以外）を期待したが、成功した" : $"終了コード {(crashed ? "（故障の注入で停止）" : st.Exit.ToString())}: {Truncate(st.Err.Length > 0 ? st.Err : st.Out)}";
        if (ok && wantCode is not null && !st.Err.Contains(wantCode, StringComparison.Ordinal)) { ok = false; detail = $"エラーコード {wantCode} を期待したが、標準エラーは: {Truncate(st.Err)}"; }
        return Record(st, line, text, ok, detail);
    }

    static string Truncate(string s) => (s.Length > 240 ? s[..240] + "…" : s).Replace("\r", "").Replace("\n", " / ");

    // ---- expect ----
    static bool Expect(State st, int line, string text, List<Token> toks)
    {
        if (toks.Count < 2) return Record(st, line, text, false, "expect の書き方: expect <path> [<引数>] <op> <値>");
        var path = toks[1].Text;
        int opIdx = toks.FindIndex(2, t => !t.Quoted && Ops.Contains(t.Text));
        var args = (opIdx < 0 ? toks.Skip(2) : toks.Skip(2).Take(opIdx - 2)).Select(t => t.Text).ToList();
        var op = opIdx < 0 ? null : toks[opIdx].Text;
        var want = opIdx < 0 ? null : string.Join(" ", toks.Skip(opIdx + 1).Select(t => t.Text));

        // 値が要らない形
        if (path == "log.lacks")
        {
            var needle = string.Join(" ", args);
            var hit = LogValues(ReadLog(st)).Any(v => v.Contains(needle, StringComparison.Ordinal));
            return Record(st, line, text, !hit, hit ? "ログに含まれています（記録の中身が漏れている）" : null);
        }

        string? actual;
        try { actual = Resolve(st, path, args); }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or ArgumentException or IOException)
        {
            return Record(st, line, text, false, ex.Message);
        }
        if (op is null || want is null) return Record(st, line, text, false, "比較の演算子（== != >= <= > < ~=）と値が要ります");
        bool ok = Compare(actual, op, want, out var why);
        return Record(st, line, text, ok, ok ? null : $"実際の値: {Truncate(actual ?? "(なし)")}{(why is null ? "" : $"（{why}）")}");
    }

    static bool Compare(string? actual, string op, string want, out string? why)
    {
        why = null;
        if (op == "~=") return actual?.Contains(want, StringComparison.Ordinal) == true;
        if (actual is null) { why = "値がない"; return op == "!="; }
        double a = 0, b = 0;
        bool numeric = double.TryParse(actual, NumberStyles.Float, CultureInfo.InvariantCulture, out a) && double.TryParse(want, NumberStyles.Float, CultureInfo.InvariantCulture, out b);
        if (op is "==" or "!=")
        {
            var eq = numeric ? a == b : string.Equals(actual, want, StringComparison.Ordinal);
            return op == "==" ? eq : !eq;
        }
        if (!numeric) { why = "数値ではない"; return false; }
        return op switch { ">=" => a >= b, "<=" => a <= b, ">" => a > b, "<" => a < b, _ => false };
    }

    static string? Resolve(State st, string path, List<string> args)
    {
        switch (path)
        {
            case "exit": return st.Exit.ToString(CultureInfo.InvariantCulture);
            case "out": return st.Out;
            case "err": return st.Err;
            case "file.exists": return File.Exists(PathOf(st, args[0])) || Directory.Exists(PathOf(st, args[0])) ? "true" : "false";
            case "file.unchanged":
            {
                var rel = args[0].Replace('\\', '/');
                var f = PathOf(st, rel);
                var h = rel.StartsWith('@') ? st.SourceHash.GetValueOrDefault(rel) : st.FixtureHash.GetValueOrDefault(rel);
                return h is not null && File.Exists(f) && LedgerFileStore.HashOf(File.ReadAllBytes(f)) == h ? "true" : "false";
            }
            case "log.count":
            {
                var filters = args.Select(a => a.Split('=', 2)).Where(p => p.Length == 2).ToList();
                return ReadLog(st).Count(l =>
                {
                    using var doc = JsonDocument.Parse(l);
                    return filters.All(f => doc.RootElement.TryGetProperty(f[0], out var v) && (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) == f[1]);   // 真偽・数値は JSON の書き方（true・false・12）で比べる
                }).ToString(CultureInfo.InvariantCulture);
            }
        }
        if (path.StartsWith("ids.next.", StringComparison.Ordinal))
            return IdAllocator.Next(LedgerStore.Load(Dir(st)), path["ids.next.".Length..][0], LedgerOps.YyMm(st.Clock.Now)).ToString(CultureInfo.InvariantCulture);
        if (path.StartsWith("check.", StringComparison.Ordinal))
        {
            var diags = LedgerValidator.Check(LedgerStore.Load(Dir(st)));
            var k = path["check.".Length..];
            return (k switch
            {
                "violations" or "errors" => diags.Count(d => d.Severity == Severity.Error),
                "warnings" => diags.Count(d => d.Severity == Severity.Warning),
                "infos" => diags.Count(d => d.Severity == Severity.Info),
                _ => diags.Count(d => d.Code == k),
            }).ToString(CultureInfo.InvariantCulture);
        }
        if (path.StartsWith("sqlite.", StringComparison.Ordinal))
        {
            var parts = path.Split('.');
            if (parts.Length != 3 || parts[2] != "count") throw new InvalidOperationException("sqlite.<表>.count の形で書いてください");
            var index = new LedgerIndex(Dir(st));
            if (!index.Exists) throw new InvalidOperationException("索引がまだありません（先に scan）");
            return index.Count(parts[1]).ToString(CultureInfo.InvariantCulture);
        }
        if (path.StartsWith("yaml.", StringComparison.Ordinal)) return YamlValue(Dir(st), path["yaml.".Length..]);
        throw new InvalidOperationException($"未知の path です: {path}");
    }

    static string Dir(State st) => st.Dir ?? throw new InvalidOperationException("先に fixture で台帳を用意してください");

    /// <summary>yaml.&lt;ID&gt;.&lt;項目の道筋&gt; の値（文字列）。ID は記録・開発アイテム・案、または seq。道筋は「.」区切りで、数字は配列の添字。</summary>
    static string? YamlValue(string dir, string rest)
    {
        var dot = rest.IndexOf('.');
        var id = dot < 0 ? rest : rest[..dot];
        var segs = dot < 0 ? [] : rest[(dot + 1)..].Split('.');
        YNode node;
        if (id == "seq") node = YamlCodec.Parse(File.ReadAllText(Path.Combine(dir, "seq.yml")));
        else
        {
            var parent = Ids.Item.IsMatch(id) ? Ids.ParentOfItem(id) : Ids.Alt.IsMatch(id) ? Ids.ParentOfAlt(id) : id;
            var file = new[] { "features", "tests", "changes", "discussions" }.Select(f => Path.Combine(dir, f, parent + ".yml")).FirstOrDefault(File.Exists)
                ?? throw new KeyNotFoundException($"ID が台帳にありません: {id}");
            node = YamlCodec.Parse(File.ReadAllText(file));
            if (parent != id)
            {
                var list = (node as YMap)?.Get(Ids.Item.IsMatch(id) ? "items" : "alternatives") as YSeq ?? throw new KeyNotFoundException($"子の一覧がありません: {id}");
                node = list.Items.FirstOrDefault(i => (i as YMap)?.Get("id") is YScalar { Text: { } t } && t == id) ?? throw new KeyNotFoundException($"ID が台帳にありません: {id}");
            }
        }
        foreach (var s in segs)
        {
            node = node switch
            {
                YMap m => m.Get(s) ?? throw new KeyNotFoundException($"項目がありません: {s}"),
                YSeq q when int.TryParse(s, out var i) && i >= 0 && i < q.Items.Count => q.Items[i],
                _ => throw new KeyNotFoundException($"道筋が違います: {s}"),
            };
        }
        return node switch
        {
            YScalar { Kind: YKind.Str } sc => sc.Text,
            YScalar { Kind: YKind.Int } n => n.Int.ToString(CultureInfo.InvariantCulture),
            YScalar { Kind: YKind.Float } f => f.Float.ToString("R", CultureInfo.InvariantCulture),
            YScalar { Kind: YKind.Bool } b => b.Bool ? "true" : "false",
            YScalar => "null",
            _ => throw new InvalidOperationException("スカラーではありません（さらに道筋を足してください）"),
        };
    }

    // ---- 全シナリオの末尾の自動検査（spec 08 §8.2.1）----
    static void AutoChecks(State st)
    {
        if (st.Dir is null) return;
        var snap = LedgerStore.Load(st.Dir);
        var diags = LedgerValidator.Check(snap);
        var errors = diags.Where(d => d.Severity == Severity.Error).ToList();
        if (!st.AllowViolations)
            st.Steps.Add(new StepResult(0, "(自動) check.violations == 0", errors.Count == 0, errors.Count == 0 ? null : $"{errors.Count} 件: {string.Join(" / ", errors.Take(3).Select(d => $"{d.Code} {d.File}"))}"));

        // 元のソースが書き換わっていない（読み取り専用。spec 02 §2.3・D-05）
        var changed = st.SourceHash.Where(kv => { var p = PathOf(st, kv.Key); return !File.Exists(p) || LedgerFileStore.HashOf(File.ReadAllBytes(p)) != kv.Value; }).Select(kv => kv.Key).ToList();
        if (st.SourceHash.Count > 0)
            st.Steps.Add(new StepResult(0, $"(自動) 元のソースが書き換わっていない（{st.SourceHash.Count} ファイル）", changed.Count == 0, changed.Count == 0 ? null : $"変わった: {string.Join(" / ", changed.Take(3))}"));

        // 漏れ検査: 台帳の記録の中身（自由な文章の項目）と、コマンドで打った文言が、ログに出ていないこと
        // 設定・採番（ledger.yml・local.yml・seq.yml）は記録の内容ではない（root の名前は、ログに出てよい名前の型）ので目印にしない
        foreach (var f in Directory.EnumerateFiles(st.Dir, "*.yml", SearchOption.AllDirectories).Where(p => !p.Contains(Path.DirectorySeparatorChar + "journal") && Path.GetFileName(p) is not ("ledger.yml" or "local.yml" or "seq.yml")))
            try { Collect(YamlCodec.Parse(File.ReadAllText(f)), st.Markers); } catch (YamlSyntaxException) { }
        var values = LogValues(ReadLog(st));
        var leaked = st.Markers.Where(m => m.Length >= 3 && values.Any(v => v.Contains(m, StringComparison.Ordinal))).ToList();
        st.Steps.Add(new StepResult(0, $"(自動) ログに記録の中身が出ていない（目印 {st.Markers.Count(m => m.Length >= 3)} 件）", leaked.Count == 0,
            leaked.Count == 0 ? null : $"ログに出ている: {string.Join(" / ", leaked.Take(3).Select(Truncate))}"));
    }

    /// <summary>ログの値（キー名は含めない）の文字列をすべて。漏れ検査は値だけを見る（root 名 "app" がキー "app" に当たるような誤検出を避ける）。</summary>
    static List<string> LogValues(IEnumerable<string> lines)
    {
        var res = new List<string>();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: res.Add(e.GetString() ?? ""); break;
                case JsonValueKind.Object: foreach (var p in e.EnumerateObject()) Walk(p.Value); break;
                case JsonValueKind.Array: foreach (var i in e.EnumerateArray()) Walk(i); break;
            }
        }
        foreach (var l in lines) { using var doc = JsonDocument.Parse(l); Walk(doc.RootElement); }
        return res;
    }

    static void Collect(YNode n, HashSet<string> into)
    {
        switch (n)
        {
            case YMap m:
                foreach (var e in m.Entries)
                    if (FreeTextKeys.Contains(e.Key) && e.Value is YScalar { Kind: YKind.Str, Text: { } t } && !Ids.Any.IsMatch(t) && !Ids.Date.IsMatch(t)) into.Add(t);
                    else Collect(e.Value, into);
                break;
            case YSeq s:
                foreach (var i in s.Items) Collect(i, into);
                break;
        }
    }
}
