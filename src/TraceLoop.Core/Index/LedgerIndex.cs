using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Index;

public enum IndexAction { None, Refresh, Rebuild, Skipped }

/// <param name="Reason">作り直した・飛ばした理由（人が読む 1 行。ログには出さない）。</param>
public sealed record RefreshResult(IndexAction Action, int Changed, int Added, int Removed, int Unreadable, long Ms, string? Reason = null, bool Initial = false);

/// <summary>保存済みの解析の見出し。<see cref="Tree"/> が今のソースと同じなら、解析し直さなくてよい。</summary>
public sealed record AnalysisState(string Root, string AnalyzerId, string AnalyzerVersion, string Tree, string Vcs, string? Rev, bool? Dirty, string Level, int Calls, int Unresolved, int Symbols, string At, long Ms, string? InputJson = null)
{
    /// <summary>0.90A: 表示する入力の品質。解析した関数・型が 1 つも無ければ「対象なし」（未解決 0/0 を「良好」と見せない）。保存する値は変えない。</summary>
    public string LevelLabel => Symbols == 0 ? Analysis.AnalysisResult.NoTarget : Level;
}

/// <summary>洗い出しの候補 1 件（変更要求・実行ごと。確定前。SQLite のみ）。</summary>
public sealed record CandidateRow(string Cr, long Run, int Rank, string Root, string Symbol, string File, string Hash, double Score, int Dist, bool InBudget, string Why, string Signals);

/// <summary>保存済みの解析結果（洗い出しが使うメモリ上の形）。</summary>
public sealed record AnalysisGraph(IReadOnlyList<AnalysisSymbol> Symbols, IReadOnlyList<AnalysisEntry> Entries, IReadOnlyList<AnalysisCall> Calls, IReadOnlyList<AnalysisData> Data, IReadOnlyList<AnalysisBranch> Branches);

public sealed record IndexStats(int Files, int Unreadable, int Entities, int Links, long DbBytes, string? LastRefreshAt, int Scans);

/// <summary>古さの調べ（書き込みなし。診断用）。</summary>
public sealed record StalePeek(bool Exists, int Changed, int Added, int Removed, bool Broken);

/// <summary>
/// 台帳の YAML の索引（SQLite、<c>cache/trace.db</c>。spec 03 §3.6.11・§3.6.13）。<b>作り直せる控え</b>: 消しても正本（YAML）から再構築できる。
/// ・古さの検知は stat 走査（パス・大きさ・更新時刻）だけ。変わったファイルだけ読み直し、ハッシュが同じなら更新しない
/// ・無い／壊れている／索引の形式が違う → 全再構築（壊れた DB は <c>cache/</c> に退避して消さない）
/// ・複数のプロセスが同時に更新しても、<c>BEGIN IMMEDIATE</c> で直列化され、後から来たほうは差分が無いことを確かめるだけで済む
/// ・WAL は更新のたびに縮め、空き領域が増えたときだけ詰める（ライフサイクル。仕様の「容量とライフサイクル」）
/// </summary>
public sealed class LedgerIndex
{
    /// <summary>索引の形式の版。変えると、次の更新で全再構築になる（移行は再構築）。</summary>
    public const int Format = 2;
    /// <summary>解析結果の表の形式の版。変えると、解析結果だけが消える（再解析が要る）。YAML の索引を作り直しても解析結果は消さない（解析は時間がかかる）。</summary>
    public const int AnalysisFormat = 2;
    public const int KeepScans = 50;
    /// <summary>空き領域が、ファイルのこの割合・この大きさを超えたら詰める。</summary>
    const double VacuumRatio = 0.30;
    const long VacuumMinFreeBytes = 8L * 1024 * 1024;
    /// <summary>診断で「大きすぎる」とみなす DB の大きさ。</summary>
    public const long WarnBytes = 256L * 1024 * 1024;

    readonly string _dir;
    public string DbPath { get; }

    public LedgerIndex(string ledgerDir)
    {
        _dir = Path.GetFullPath(ledgerDir);
        DbPath = Path.Combine(_dir, "cache", "trace.db");
    }

    public bool Exists => File.Exists(DbPath);

    // =====================================================================================  接続・スキーマ

    SqliteConnection Connect(bool readOnly = false)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = DbPath, Pooling = false, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        Exec(c, "pragma busy_timeout=5000");
        return c;
    }

    static void Exec(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    static T? Scalar<T>(SqliteConnection c, string sql, params (string, object?)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        var r = cmd.ExecuteScalar();
        return r is null or DBNull ? default : (T)Convert.ChangeType(r, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    /// <summary>DB の設定。トランザクションの外で（WAL への切り替えは、トランザクションの中ではできない）。</summary>
    static void Pragmas(SqliteConnection c)
    {
        Exec(c, "pragma auto_vacuum=incremental");   // 新しい DB のときだけ効く（空き領域を後から小さく返せるように）
        Exec(c, "pragma journal_mode=wal");
        Exec(c, "pragma synchronous=normal");
    }

    static void CreateTables(SqliteConnection c)
    {
        Exec(c, """
            create table if not exists meta(key text primary key, value text);
            create table if not exists files(rel text primary key, size integer not null, mtime integer not null, hash text not null, kind text not null, id text, ok integer not null);
            create table if not exists entities(id text primary key, kind text not null, parent text, file text not null, status text not null, title text not null, created_at text, updated_at text);
            create index if not exists ix_entities_file on entities(file);
            create index if not exists ix_entities_kind_status on entities(kind, status);
            create index if not exists ix_entities_parent on entities(parent);
            create table if not exists links(src text not null, dst text not null, field text not null, file text not null);
            create index if not exists ix_links_dst on links(dst);
            create index if not exists ix_links_src on links(src);
            create index if not exists ix_links_file on links(file);
            create virtual table if not exists search using fts5(id unindexed, body, tokenize='trigram');
            create table if not exists search_map(file text not null, rowid integer not null);
            create index if not exists ix_search_map_file on search_map(file);
            create table if not exists scans(id integer primary key autoincrement, at text not null, root text not null, files integer not null, bytes integer not null, ms integer not null, ok integer not null);
            """);
        CreateAnalysisTables(c);
    }

    /// <summary>解析結果の表（root ごとに最新の 1 回の分だけ持つ。スキャンのたびに置き換える）。</summary>
    static void CreateAnalysisTables(SqliteConnection c)
    {
        Exec(c, """
            create table if not exists an_state(root text primary key, analyzer_id text not null, analyzer_version text not null, tree text not null, vcs text not null, rev text, dirty integer, level text not null, calls integer not null, unresolved integer not null, symbols integer not null, at text not null, ms integer not null, input_json text not null);
            create table if not exists an_symbols(root text not null, symbol text not null, kind text not null, project text, file text not null, container text, hash text not null, tokens integer, fp text, line_from integer, line_to integer, synthetic integer, generated integer, terms text, comment text, types text, wire integer, primary key(root, symbol));
            create index if not exists ix_an_symbols_file on an_symbols(root, file);
            create index if not exists ix_an_symbols_container on an_symbols(root, container);
            create table if not exists an_entries(root text not null, symbol text not null, kind text not null, certainty text not null, evidence text);
            create index if not exists ix_an_entries_symbol on an_entries(root, symbol);
            create table if not exists an_calls(root text not null, src text not null, dst text not null, certainty text not null, via text not null, count integer not null);
            create index if not exists ix_an_calls_src on an_calls(root, src);
            create index if not exists ix_an_calls_dst on an_calls(root, dst);
            create table if not exists an_data(root text not null, symbol text not null, target text not null, access text not null, certainty text not null, count integer not null);
            create index if not exists ix_an_data_symbol on an_data(root, symbol);
            create index if not exists ix_an_data_target on an_data(root, target);
            create table if not exists an_branches(root text not null, symbol text not null, kind text not null, locator text not null);
            create index if not exists ix_an_branches_symbol on an_branches(root, symbol);
            create table if not exists candidates(cr text not null, run integer not null, rank integer not null, root text not null, symbol text not null, file text not null, hash text not null, score real not null, dist integer not null, in_budget integer not null, why text not null, signals text not null, primary key(cr, run, rank));
            create index if not exists ix_candidates_symbol on candidates(cr, run, symbol);
            """);
    }

    static void DropAnalysis(SqliteConnection c)
    {
        foreach (var t in new[] { "candidates", "an_branches", "an_data", "an_calls", "an_entries", "an_symbols", "an_state" }) Exec(c, $"drop table if exists {t}");
    }

    static void DropAll(SqliteConnection c)
    {
        // YAML から作る表と、スキャンの履歴だけを落とす。解析結果（an_*）は別（AnalysisFormat が変わったときだけ落とす）
        foreach (var t in new[] { "search_map", "search", "links", "entities", "files", "scans" }) Exec(c, $"drop table if exists {t}");
    }

    // =====================================================================================  stat 走査

    static readonly string[] Folders = ["features", "tests", "changes", "discussions"];

    /// <summary>索引の対象のファイル（ledger.yml・local.yml・seq.yml と各記録）の stat。キーは台帳からの相対パス（/ 区切り）。</summary>
    Dictionary<string, (long Size, long Mtime)> StatScan()
    {
        var res = new Dictionary<string, (long, long)>();
        void Add(string path)
        {
            var fi = new FileInfo(path);
            if (fi.Exists) res[LedgerStore.Rel(_dir, path)] = (fi.Length, fi.LastWriteTimeUtc.Ticks);
        }
        foreach (var f in new[] { "ledger.yml", "local.yml", "seq.yml" }) Add(Path.Combine(_dir, f));
        foreach (var folder in Folders)
        {
            var d = new DirectoryInfo(Path.Combine(_dir, folder));
            if (!d.Exists) continue;
            foreach (var fi in d.EnumerateFiles("*.yml")) res[$"{folder}/{fi.Name}"] = (fi.Length, fi.LastWriteTimeUtc.Ticks);
        }
        return res;
    }

    static string KindOf(string rel) => rel switch
    {
        "ledger.yml" => "ledger", "local.yml" => "local", "seq.yml" => "seq",
        _ when rel.StartsWith("features/") => "feature", _ when rel.StartsWith("tests/") => "test",
        _ when rel.StartsWith("changes/") => "change", _ => "discussion",
    };

    // =====================================================================================  更新

    /// <summary>
    /// 索引を YAML の今の状態に合わせる。<paramref name="force"/> で全再構築。<paramref name="log"/> があり、外からの変更を検知したときは <c>ledger.stale</c> を出す
    /// （自分の書き込みの直後の更新では出さない: <paramref name="quiet"/>）。
    /// </summary>
    public RefreshResult Refresh(bool force = false, TraceLog? log = null, bool quiet = false)
    {
        var sw = Stopwatch.StartNew();
        string? reason = force ? "指定により作り直し" : null;
        RefreshResult result;
        try
        {
            result = RefreshCore(force, ref reason, sw);
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 11 or 26 or 14 or 10)   // CORRUPT・NOTADB・CANTOPEN・IOERR: 壊れた DB は退避して作り直す
        {
            Quarantine();
            reason = "索引が壊れていたため作り直し";
            result = RefreshCore(true, ref reason, sw);
        }
        // 初めての作成は「古さの検知」ではないので記録しない（ledger.stale は、既存の索引が古かった・壊れていた・形式が違ったとき）
        if (!quiet && log is not null && !result.Initial && result.Action is IndexAction.Refresh or IndexAction.Rebuild)
            log.Write(new LedgerStaleEvent(result.Changed, result.Added, result.Removed, result.Action == IndexAction.Rebuild ? LogStaleAction.Rebuild : LogStaleAction.Refresh, result.Ms));
        return result;
    }

    RefreshResult RefreshCore(bool force, ref string? reason, Stopwatch sw)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        var existed = Exists;
        using var c = Connect();
        Pragmas(c);
        CreateTables(c);
        // 書き込みの順番待ちを先に済ませる（同時に来たプロセスは、ここで直列になり、あとから来たほうは差分なしで終わる）
        Exec(c, "begin immediate");
        try
        {
            var format = Scalar<string>(c, "select value from meta where key='format'");
            var rebuild = force || (format is not null && format != Format.ToString()) || (!existed);
            if (rebuild)
            {
                if (existed && !force) reason ??= format is not null ? "索引の形式が変わったため作り直し" : "索引が空のため作り直し";
                reason ??= existed ? "索引を作り直し" : "初めての作成";
                DropAll(c);
                CreateTables(c);
                Exec(c, "insert or replace into meta(key,value) values('format',$f)", ("$f", Format.ToString()));
            }
            else if (format is null)
            {
                rebuild = true; reason ??= "索引が空のため作り直し";
                Exec(c, "insert or replace into meta(key,value) values('format',$f)", ("$f", Format.ToString()));
            }

            var anFormat = Scalar<string>(c, "select value from meta where key='an_format'");
            if (anFormat != AnalysisFormat.ToString())
            {
                DropAnalysis(c);
                CreateAnalysisTables(c);
                Exec(c, "insert or replace into meta(key,value) values('an_format',$f)", ("$f", AnalysisFormat.ToString()));
            }

            var stat = StatScan();
            var known = new Dictionary<string, (long Size, long Mtime, string Hash)>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "select rel,size,mtime,hash from files";
                using var r = cmd.ExecuteReader();
                while (r.Read()) known[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2), r.GetString(3));
            }

            int changed = 0, added = 0, removed = 0, unreadable = 0;
            foreach (var rel in known.Keys.Where(k => !stat.ContainsKey(k)).ToList()) { DeleteFile(c, rel); removed++; }
            foreach (var (rel, st) in stat)
            {
                var isNew = !known.TryGetValue(rel, out var old);
                if (!isNew && old.Size == st.Size && old.Mtime == st.Mtime) continue;
                byte[] bytes;
                try { bytes = SharedIo.ReadAllBytes(Path.Combine(_dir, rel.Replace('/', Path.DirectorySeparatorChar))); }
                catch (IOException) { continue; }   // 読めない間は次の機会に（古いままの行が残る）
                var hash = LedgerFileStore.HashOf(bytes);
                if (!isNew && hash == old.Hash)
                {
                    Exec(c, "update files set size=$s, mtime=$m where rel=$r", ("$s", st.Size), ("$m", st.Mtime), ("$r", rel));   // 内容が同じなら中身は読み直さない
                    continue;
                }
                if (!isNew) DeleteFile(c, rel);
                if (!Index(c, rel, st, hash, bytes)) unreadable++;
                if (isNew) added++; else changed++;
            }

            var action = rebuild ? IndexAction.Rebuild : changed + added + removed > 0 ? IndexAction.Refresh : IndexAction.None;
            if (action != IndexAction.None || Scalar<string>(c, "select value from meta where key='last_refresh_at'") is null)
                Exec(c, "insert or replace into meta(key,value) values('last_refresh_at',$t)", ("$t", AmbientClock.Default.GetLocalNow().ToString("yyyy-MM-dd'T'HH:mm:sszzz")));
            Exec(c, "commit");
            Maintain(c);
            return new RefreshResult(action, changed, added, removed, unreadable, sw.ElapsedMilliseconds, action == IndexAction.Rebuild ? reason : null, Initial: !existed);
        }
        catch
        {
            try { Exec(c, "rollback"); } catch (SqliteException) { }
            throw;
        }
    }

    static void DeleteFile(SqliteConnection c, string rel)
    {
        // 全文検索の表は file 列で引けない（索引が無く、全表を走査する）ので、取り込み時に控えた rowid で消す
        Exec(c, "delete from search where rowid in (select rowid from search_map where file=$f)", ("$f", rel));
        Exec(c, "delete from search_map where file=$f", ("$f", rel));
        Exec(c, "delete from links where file=$f", ("$f", rel));
        Exec(c, "delete from entities where file=$f", ("$f", rel));
        Exec(c, "delete from files where rel=$f", ("$f", rel));
    }

    /// <summary>1 ファイルを読んで索引に入れる。読めない（スキーマ違反・YAML の誤り）ときは ok=0 の行だけを残す。</summary>
    bool Index(SqliteConnection c, string rel, (long Size, long Mtime) st, string hash, byte[] bytes)
    {
        var kind = KindOf(rel);
        string? id = kind is "feature" or "test" or "change" or "discussion" ? Path.GetFileNameWithoutExtension(rel) : null;
        bool ok = true;
        Entity? entity = null;
        try
        {
            var node = YamlCodec.Parse(YamlCodec.ToText(bytes));
            var diags = new List<Diag>();
            entity = kind switch
            {
                "feature" => LedgerCodec.ReadFeature(node, rel, diags),
                "test" => LedgerCodec.ReadTestItem(node, rel, diags),
                "change" => LedgerCodec.ReadChangeRequest(node, rel, diags),
                "discussion" => LedgerCodec.ReadDiscussion(node, rel, diags),
                "ledger" => Probe(LedgerCodec.ReadLedgerConfig(node, rel, diags), diags),
                "local" => Probe(LedgerCodec.ReadLocalConfig(node, rel, diags), diags),
                _ => Probe(LedgerCodec.ReadSeq(node, rel, diags), diags),
            };
            ok = diags.All(d => d.Severity != Severity.Error);
            if (id is not null && entity is not null && entity.Id != id) { ok = false; entity = null; }
        }
        catch (YamlSyntaxException) { ok = false; }
        Exec(c, "insert into files(rel,size,mtime,hash,kind,id,ok) values($r,$s,$m,$h,$k,$i,$o)",
            ("$r", rel), ("$s", st.Size), ("$m", st.Mtime), ("$h", hash), ("$k", kind), ("$i", id), ("$o", ok ? 1 : 0));
        if (entity is not null && ok)
        {
            var (rows, links) = IndexExtractor.Extract(entity, rel);
            foreach (var r in rows)
            {
                Exec(c, "insert or replace into entities(id,kind,parent,file,status,title,created_at,updated_at) values($i,$k,$p,$f,$s,$t,$c,$u)",
                    ("$i", r.Id), ("$k", r.Kind.ToString()), ("$p", r.Parent), ("$f", r.File), ("$s", r.Status), ("$t", r.Title), ("$c", r.CreatedAt), ("$u", r.UpdatedAt));
                Exec(c, "insert into search(id,body) values($i,$b)", ("$i", r.Id), ("$b", r.SearchText));
                Exec(c, "insert into search_map(file,rowid) values($f,last_insert_rowid())", ("$f", r.File));
            }
            foreach (var l in links) Exec(c, "insert into links(src,dst,field,file) values($s,$d,$f,$file)", ("$s", l.Src), ("$d", l.Dst), ("$f", l.Field), ("$file", rel));
        }
        return ok;
    }

    static Entity? Probe(object? parsed, List<Diag> diags) => null;   // 設定・採番は、読めるかどうかだけを控える

    /// <summary>更新のあとの手入れ（ライフサイクル）: WAL を縮め、空き領域が増えていたら詰める。</summary>
    void Maintain(SqliteConnection c)
    {
        Exec(c, "pragma wal_checkpoint(truncate)");
        var pageSize = Scalar<long>(c, "pragma page_size");
        var pages = Scalar<long>(c, "pragma page_count");
        var free = Scalar<long>(c, "pragma freelist_count");
        if (free * pageSize >= VacuumMinFreeBytes && pages > 0 && (double)free / pages >= VacuumRatio)
        {
            Exec(c, "pragma incremental_vacuum");
            Exec(c, "pragma wal_checkpoint(truncate)");
        }
    }

    /// <summary>壊れた DB を <c>cache/</c> に退避する（消さない。調べられるように 1 つだけ残す）。</summary>
    void Quarantine()
    {
        foreach (var ext in new[] { "", "-wal", "-shm" })
        {
            var f = DbPath + ext;
            if (!File.Exists(f)) continue;
            try
            {
                if (ext == "") File.Move(f, DbPath + ".broken", overwrite: true);
                else File.Delete(f);
            }
            catch (IOException) { /* 掴まれていれば次の機会に */ }
        }
    }

    // =====================================================================================  調べる（書かない）

    /// <summary>古さの調べ（stat だけ。書かない）。診断用。</summary>
    public StalePeek Peek()
    {
        if (!Exists) return new StalePeek(false, 0, 0, 0, false);
        try
        {
            using var c = Connect(readOnly: true);
            var known = new Dictionary<string, (long, long)>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "select rel,size,mtime from files";
                using var r = cmd.ExecuteReader();
                while (r.Read()) known[r.GetString(0)] = (r.GetInt64(1), r.GetInt64(2));
            }
            var stat = StatScan();
            return new StalePeek(true, stat.Count(kv => known.TryGetValue(kv.Key, out var k) && k != kv.Value), stat.Count(kv => !known.ContainsKey(kv.Key)), known.Count(kv => !stat.ContainsKey(kv.Key)), false);
        }
        catch (SqliteException)
        {
            return new StalePeek(true, 0, 0, 0, true);
        }
    }

    public IndexStats Stats()
    {
        using var c = Connect(readOnly: true);
        // WAL（-wal・-shm）は、別のプロセスが作ったり消したりする。数える間に消えたものは 0 とみなす
        static long Len(string f) { try { return new FileInfo(f).Length; } catch (IOException) { return 0; } }
        long bytes = new[] { "", "-wal", "-shm" }.Sum(e => Len(DbPath + e));
        return new IndexStats(
            Scalar<int>(c, "select count(*) from files"), Scalar<int>(c, "select count(*) from files where ok=0"),
            Scalar<int>(c, "select count(*) from entities"), Scalar<int>(c, "select count(*) from links"),
            bytes, Scalar<string>(c, "select value from meta where key='last_refresh_at'"), Scalar<int>(c, "select count(*) from scans"));
    }

    static readonly HashSet<string> CountTables = ["files", "entities", "links", "scans", "an_symbols", "an_entries", "an_calls", "an_data", "an_branches", "an_state", "candidates"];

    /// <summary>表の行数（シナリオの <c>sqlite.&lt;表&gt;.count</c>）。</summary>
    public long Count(string table)
    {
        if (!CountTables.Contains(table)) throw new ArgumentException($"数えられる表は {string.Join("・", CountTables)} です");
        using var c = Connect(readOnly: true);
        return Scalar<long>(c, $"select count(*) from {table}");
    }

    /// <summary>状態ごとの件数（種類 F・T・C・Q・i・a）。</summary>
    public Dictionary<(char Kind, string Status), int> CountsByStatus()
    {
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select kind,status,count(*) from entities group by kind,status";
        using var r = cmd.ExecuteReader();
        var res = new Dictionary<(char, string), int>();
        while (r.Read()) res[(r.GetString(0)[0], r.GetString(1))] = r.GetInt32(2);
        return res;
    }

    /// <summary>この ID を指している記録（逆向きのつながり）。</summary>
    public List<(string Src, string Field)> Backlinks(string id)
    {
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select src,field from links where dst=$d order by src,field";
        cmd.Parameters.AddWithValue("$d", id);
        using var r = cmd.ExecuteReader();
        var res = new List<(string, string)>();
        while (r.Read()) res.Add((r.GetString(0), r.GetString(1)));
        return res;
    }

    /// <summary>題名・本文の検索。3 文字以上は全文検索の索引（trigram）、2 文字以下は LIKE（trigram は 3 文字未満を引けない）。</summary>
    public List<string> Find(string text)
    {
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        if (text.Length >= 3)
        {
            cmd.CommandText = "select distinct id from search where search match $q order by id";
            cmd.Parameters.AddWithValue("$q", "\"" + text.Replace("\"", "\"\"") + "\"");
        }
        else
        {
            cmd.CommandText = "select distinct id from search where body like $q escape '\\' order by id";
            cmd.Parameters.AddWithValue("$q", "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
        }
        using var r = cmd.ExecuteReader();
        var res = new List<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    // =====================================================================================  解析結果

    /// <summary>この root の解析結果を、最新の 1 回の分だけ置き換えて保存する（古い版は持たない。spec 03 §3.6.15）。</summary>
    public void StoreAnalysis(AnalysisResult r, DateTimeOffset at, long ms)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var c = Connect();
        Pragmas(c);
        CreateTables(c);
        Exec(c, "insert or ignore into meta(key,value) values('an_format',$f)", ("$f", AnalysisFormat.ToString()));
        Exec(c, "begin immediate");
        try
        {
            var root = r.Source.Root;
            foreach (var t in new[] { "an_symbols", "an_entries", "an_calls", "an_data", "an_branches", "an_state" }) Exec(c, $"delete from {t} where root=$r", ("$r", root));
            Exec(c, "insert into an_state(root,analyzer_id,analyzer_version,tree,vcs,rev,dirty,level,calls,unresolved,symbols,at,ms,input_json) values($r,$ai,$av,$t,$v,$rev,$d,$l,$c,$u,$s,$a,$m,$j)",
                ("$r", root), ("$ai", r.Analyzer.Id), ("$av", r.Analyzer.Version), ("$t", r.Source.Tree), ("$v", r.Source.Vcs), ("$rev", r.Source.Rev), ("$d", r.Source.Dirty is { } dd ? (dd ? 1 : 0) : null),
                ("$l", r.Input.Level), ("$c", r.Input.Calls), ("$u", r.Input.UnresolvedCalls), ("$s", r.Symbols.Count), ("$a", at.ToString("yyyy-MM-dd'T'HH:mm:sszzz")), ("$m", ms),
                ("$j", System.Text.Json.JsonSerializer.Serialize(r.Input)));
            foreach (var s in r.Symbols)
                Exec(c, "insert or replace into an_symbols(root,symbol,kind,project,file,container,hash,tokens,fp,line_from,line_to,synthetic,generated,terms,comment,types,wire) values($r,$s,$k,$p,$f,$c,$h,$t,$fp,$lf,$lt,$sy,$g,$tm,$cm,$ty,$w)",
                    ("$r", root), ("$s", s.Symbol), ("$k", s.Kind), ("$p", s.Project), ("$f", s.File), ("$c", s.Container), ("$h", s.Hash), ("$t", s.Tokens), ("$fp", s.Fp),
                    ("$lf", s.Lines?[0]), ("$lt", s.Lines?[1]), ("$sy", s.Synthetic is true ? 1 : null), ("$g", s.Generated is true ? 1 : null), ("$tm", s.Terms), ("$cm", s.Comment),
                    ("$ty", s.Types is { Count: > 0 } ? string.Join((char)10, s.Types) : null), ("$w", s.Wire is true ? 1 : null));
            foreach (var e in r.Entries) Exec(c, "insert into an_entries(root,symbol,kind,certainty,evidence) values($r,$s,$k,$c,$e)", ("$r", root), ("$s", e.Symbol), ("$k", e.Kind), ("$c", e.Certainty), ("$e", e.Evidence));
            foreach (var x in r.Calls) Exec(c, "insert into an_calls(root,src,dst,certainty,via,count) values($r,$s,$d,$c,$v,$n)", ("$r", root), ("$s", x.From), ("$d", x.To), ("$c", x.Certainty), ("$v", x.Via), ("$n", x.Count));
            foreach (var x in r.Data) Exec(c, "insert into an_data(root,symbol,target,access,certainty,count) values($r,$s,$t,$a,$c,$n)", ("$r", root), ("$s", x.Symbol), ("$t", x.Target), ("$a", x.Access), ("$c", x.Certainty), ("$n", x.Count));
            foreach (var b in r.Branches) Exec(c, "insert into an_branches(root,symbol,kind,locator) values($r,$s,$k,$l)", ("$r", root), ("$s", b.Symbol), ("$k", b.Kind), ("$l", b.Locator));
            Exec(c, "commit");
        }
        catch
        {
            try { Exec(c, "rollback"); } catch (SqliteException) { }
            throw;
        }
        Maintain(c);
    }

    /// <summary>この root の保存済みの解析の見出し（無ければ null）。</summary>
    public AnalysisState? GetAnalysisState(string root)
    {
        if (!Exists) return null;
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select analyzer_id,analyzer_version,tree,vcs,rev,dirty,level,calls,unresolved,symbols,at,ms,input_json from an_state where root=$r";
        cmd.Parameters.AddWithValue("$r", root);
        try
        {
            using var rd = cmd.ExecuteReader();
            if (!rd.Read()) return null;
            return new AnalysisState(root, rd.GetString(0), rd.GetString(1), rd.GetString(2), rd.GetString(3), rd.IsDBNull(4) ? null : rd.GetString(4), rd.IsDBNull(5) ? null : rd.GetInt32(5) == 1,
                rd.GetString(6), rd.GetInt32(7), rd.GetInt32(8), rd.GetInt32(9), rd.GetString(10), rd.GetInt64(11), rd.GetString(12));
        }
        catch (SqliteException) { return null; }   // 表がまだ無い（解析をしていない）
    }

    /// <summary>この root の保存済みの解析結果を、洗い出しが使う形（メモリ上のグラフ）で読む。</summary>
    public AnalysisGraph? LoadGraph(string root)
    {
        if (GetAnalysisState(root) is null) return null;
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        List<T> Read<T>(string sql, Func<SqliteDataReader, T> map)
        {
            cmd.CommandText = sql;
            cmd.Parameters.Clear();
            cmd.Parameters.AddWithValue("$r", root);
            using var rd = cmd.ExecuteReader();
            var res = new List<T>();
            while (rd.Read()) res.Add(map(rd));
            return res;
        }
        string? S(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var symbols = Read("select symbol,kind,project,file,container,hash,tokens,fp,line_from,line_to,synthetic,generated,terms,comment,types,wire from an_symbols where root=$r order by symbol",
            r => new AnalysisSymbol(r.GetString(0), r.GetString(1), S(r, 2), r.GetString(3), S(r, 4), r.GetString(5), r.IsDBNull(6) ? null : r.GetInt32(6), S(r, 7),
                r.IsDBNull(8) ? null : new[] { r.GetInt32(8), r.GetInt32(9) }, r.IsDBNull(10) ? null : true, r.IsDBNull(11) ? null : true,
                S(r, 12), S(r, 13), S(r, 14)?.Split((char)10), r.IsDBNull(15) ? null : true));
        var entries = Read("select symbol,kind,certainty,evidence from an_entries where root=$r order by symbol,kind", r => new AnalysisEntry(r.GetString(0), r.GetString(1), r.GetString(2), S(r, 3)));
        var calls = Read("select src,dst,certainty,via,count from an_calls where root=$r order by src,dst,via", r => new AnalysisCall(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        var data = Read("select symbol,target,access,certainty,count from an_data where root=$r order by symbol,target,access", r => new AnalysisData(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        var branches = Read("select symbol,kind,locator from an_branches where root=$r order by symbol,rowid", r => new AnalysisBranch(r.GetString(0), r.GetString(1), r.GetString(2)));
        return new AnalysisGraph(symbols, entries, calls, data, branches);
    }

    // =====================================================================================  洗い出しの候補

    /// <summary>候補の保持（spec 03 §3.6.15）: 変更要求ごとに最新の 3 実行まで。完了・中止から 30 日たった変更要求の候補は消す。</summary>
    public const int KeepRuns = 3;
    public const int ClosedKeepDays = 30;

    /// <summary>この実行の候補を保存する（同じ変更要求・実行があれば置き換える）。古い実行と、閉じて 30 日たった変更要求の分は消す。</summary>
    public void StoreCandidates(string cr, long run, IReadOnlyList<CandidateRow> rows, DateTimeOffset now)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(DbPath)!);
        using var c = Connect();
        Pragmas(c);
        CreateTables(c);
        Exec(c, "insert or ignore into meta(key,value) values('an_format',$f)", ("$f", AnalysisFormat.ToString()));
        Exec(c, "begin immediate");
        try
        {
            Exec(c, "delete from candidates where cr=$c and run=$r", ("$c", cr), ("$r", run));
            foreach (var x in rows)
                Exec(c, "insert into candidates(cr,run,rank,root,symbol,file,hash,score,dist,in_budget,why,signals) values($c,$r,$k,$o,$s,$f,$h,$sc,$d,$b,$w,$g)",
                    ("$c", cr), ("$r", run), ("$k", x.Rank), ("$o", x.Root), ("$s", x.Symbol), ("$f", x.File), ("$h", x.Hash), ("$sc", x.Score), ("$d", x.Dist), ("$b", x.InBudget ? 1 : 0), ("$w", x.Why), ("$g", x.Signals));
            Exec(c, "delete from candidates where cr=$c and run <= (select max(run) from candidates where cr=$c) - $k", ("$c", cr), ("$k", KeepRuns));
            var cut = now.AddDays(-ClosedKeepDays).ToString("yyyy-MM-dd'T'HH:mm:sszzz");
            // 閉じた変更要求（完了・中止）。YAML の索引がまだ無ければ entities が空なので何も消えない
            Exec(c, "delete from candidates where cr in (select id from entities where kind='C' and status in ('完了','中止') and coalesce(updated_at, created_at, '') < $cut)", ("$cut", cut));
            Exec(c, "commit");
        }
        catch
        {
            try { Exec(c, "rollback"); } catch (SqliteException) { }
            throw;
        }
    }

    /// <summary>変更要求の最新の実行の番号（無ければ null）。</summary>
    public long? LatestCandidateRun(string cr)
    {
        if (!Exists) return null;
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select max(run) from candidates where cr=$c";
        cmd.Parameters.AddWithValue("$c", cr);
        try { return cmd.ExecuteScalar() is long n ? n : null; }
        catch (SqliteException) { return null; }
    }

    /// <summary>この実行の候補を順位順に読む（無ければ空）。</summary>
    public IReadOnlyList<CandidateRow> LoadCandidates(string cr, long run)
    {
        if (!Exists) return [];
        using var c = Connect(readOnly: true);
        using var cmd = c.CreateCommand();
        cmd.CommandText = "select cr,run,rank,root,symbol,file,hash,score,dist,in_budget,why,signals from candidates where cr=$c and run=$r order by rank";
        cmd.Parameters.AddWithValue("$c", cr);
        cmd.Parameters.AddWithValue("$r", run);
        try
        {
            using var rd = cmd.ExecuteReader();
            var res = new List<CandidateRow>();
            while (rd.Read()) res.Add(new CandidateRow(rd.GetString(0), rd.GetInt64(1), rd.GetInt32(2), rd.GetString(3), rd.GetString(4), rd.GetString(5), rd.GetString(6), rd.GetDouble(7), rd.GetInt32(8), rd.GetInt32(9) == 1, rd.GetString(10), rd.GetString(11)));
            return res;
        }
        catch (SqliteException) { return []; }
    }

    // =====================================================================================  スキャンの記録

    /// <summary>スキャンの履歴を 1 件足し、最新 <see cref="KeepScans"/> 件だけを残す（ライフサイクル）。</summary>
    public void RecordScan(string root, long files, long bytes, long ms, bool ok, DateTimeOffset at)
    {
        using var c = Connect();
        Exec(c, "insert into scans(at,root,files,bytes,ms,ok) values($a,$r,$f,$b,$m,$o)",
            ("$a", at.ToString("yyyy-MM-dd'T'HH:mm:sszzz")), ("$r", root), ("$f", files), ("$b", bytes), ("$m", ms), ("$o", ok ? 1 : 0));
        Exec(c, "delete from scans where id not in (select id from scans order by id desc limit $k)", ("$k", KeepScans));
    }
}
