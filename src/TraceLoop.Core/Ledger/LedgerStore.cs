using System.Text.RegularExpressions;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

/// <summary>台帳フォルダを読んだ結果（読み取り専用）。読めないファイルは診断に積み、他のファイルの読み込みは続ける（spec 03 §3.6.12）。</summary>
public sealed class LedgerSnapshot
{
    public required string Dir { get; init; }
    public LedgerConfig? Config { get; set; }
    public LocalConfig? Local { get; set; }
    public Seq? Seq { get; set; }
    public Dictionary<string, Feature> Features { get; } = [];
    public Dictionary<string, TestItem> TestItems { get; } = [];
    public Dictionary<string, ChangeRequest> ChangeRequests { get; } = [];
    public Dictionary<string, Discussion> Discussions { get; } = [];
    public List<Diag> Diags { get; } = [];

    /// <summary>読めなかったファイルも含め、ファイル名から分かる ID。「存在しない ID」の誤報（連鎖）を避けるために使う。</summary>
    public HashSet<string> PresentIds { get; } = [];
    /// <summary>ID → 台帳フォルダからの相対パス（/ 区切り）。</summary>
    public Dictionary<string, string> FileOf { get; } = [];
    /// <summary>このツールより新しい schema の台帳。内容は解釈せず、読み取り専用として扱う。</summary>
    public bool NewerSchema { get; set; }
    public bool Loadable => Config is not null && !NewerSchema;

    /// <summary>
    /// 0.81B: 読み込んだ時点で seq.yml があったのに読めなかった（壊れている・開けない）。読み込み後にファイルの有無を見直さない:
    /// 無い台帳を読んだ直後に他のプロセスが最初の採番で seq.yml を作ると、「あるのに読めていない」と取り違えて ID の払い出しを断っていた（CI で 4 プロセスの同時登録が稀に落ちた）。
    /// </summary>
    public bool SeqUnreadable { get; set; }

    /// <summary>読んだファイル（ledger.yml・local.yml・seq.yml・各記録）の内容のハッシュ（相対パス → SHA-256）。書き込みの照合（読んだ後に他で変わっていないか）に使う。</summary>
    public Dictionary<string, string> FileHash { get; } = [];

    /// <summary>記録の入れ替えを試すための複製（書く前に「操作後の状態」を検査する。spec 03 §3.6.13）。</summary>
    public LedgerSnapshot Clone()
    {
        var c = new LedgerSnapshot { Dir = Dir, Config = Config, Local = Local, Seq = Seq, NewerSchema = NewerSchema, SeqUnreadable = SeqUnreadable };
        foreach (var (k, v) in Features) c.Features[k] = v;
        foreach (var (k, v) in TestItems) c.TestItems[k] = v;
        foreach (var (k, v) in ChangeRequests) c.ChangeRequests[k] = v;
        foreach (var (k, v) in Discussions) c.Discussions[k] = v;
        c.PresentIds.UnionWith(PresentIds);
        foreach (var (k, v) in FileOf) c.FileOf[k] = v;
        foreach (var (k, v) in FileHash) c.FileHash[k] = v;
        return c;
    }
}

public static class LedgerStore
{
    public const int SupportedSchema = 1;

    static readonly (string Folder, Regex Pattern, string Form)[] Folders =
    [
        ("features", Ids.F, "F2611_001.yml"),
        ("tests", Ids.T, "T2611_001.yml"),
        ("changes", Ids.C, "C2611_001.yml"),
        ("discussions", Ids.Q, "Q2611_001.yml"),
    ];

    static readonly string[] SyncFolderNames = ["OneDrive", "Dropbox", "Google Drive", "iCloudDrive", "Box"];

    public static string Rel(string dir, string path) => Path.GetRelativePath(dir, path).Replace('\\', '/');

    /// <summary>台帳フォルダの場所の注意（ネットワークドライブ・同期フォルダ。spec 03 §3.6.13）。</summary>
    public static IEnumerable<Diag> LocationWarnings(string dir)
    {
        var full = Path.GetFullPath(dir);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            yield return new Diag(Severity.Warning, "W_LOCATION", ".", "", 0, "台帳がネットワーク上（UNC パス）にあります。ロックと置き換えの原子性が保証されないので、ローカルのフォルダに置くことを勧めます");
        var seg = full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var name in SyncFolderNames)
            if (seg.Any(s => s.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
            {
                yield return new Diag(Severity.Warning, "W_LOCATION", ".", "", 0, $"台帳が同期フォルダ（{name}）の下にあります。同時の書き換え・置き換えの原子性が保証されないので、ローカルのフォルダに置くことを勧めます");
                break;
            }
    }

    public static LedgerSnapshot Load(string dir)
    {
        var snap = new LedgerSnapshot { Dir = Path.GetFullPath(dir) };
        var d = snap.Diags;
        var ledgerYml = Path.Combine(snap.Dir, "ledger.yml");
        if (!File.Exists(ledgerYml))
        {
            d.Add(new Diag(Severity.Error, "E_YAML", "ledger.yml", "", 0, "ledger.yml がありません（台帳のフォルダではありません）"));
            return snap;
        }
        if (TryRead(snap, ledgerYml) is { } cfgNode)
        {
            // schema が新しいときは中身を解釈しない（未知の項目を誤って「書き間違い」と報告しないため）
            if (cfgNode is YMap m && m.Get("schema") is YScalar { Kind: YKind.Int, Int: > SupportedSchema } ns)
            {
                snap.NewerSchema = true;
                d.Add(new Diag(Severity.Warning, "W_SCHEMA_NEWER", "ledger.yml", "schema", m.Entries.First(e => e.Key == "schema").Line,
                    $"台帳の schema（{ns.Int}）がこのツールの対応（{SupportedSchema}）より新しいため、読み取り専用で扱い、中身の検査はしません。ツールを更新してください"));
                return snap;
            }
            snap.Config = LedgerCodec.ReadLedgerConfig(cfgNode, "ledger.yml", d);
        }

        var local = Path.Combine(snap.Dir, "local.yml");
        if (File.Exists(local) && TryRead(snap, local) is { } ln) snap.Local = LedgerCodec.ReadLocalConfig(ln, "local.yml", d);
        var seq = Path.Combine(snap.Dir, "seq.yml");
        if (File.Exists(seq))
        {
            if (TryRead(snap, seq) is { } sn) snap.Seq = LedgerCodec.ReadSeq(sn, "seq.yml", d);
            snap.SeqUnreadable = snap.Seq is null;
        }
        else d.Add(new Diag(Severity.Info, "I_SEQ", "seq.yml", "", 0, "seq.yml がありません（各ファイルの最大の ID から作り直せます）"));

        foreach (var (folder, pattern, form) in Folders)
        {
            var fdir = Path.Combine(snap.Dir, folder);
            if (!Directory.Exists(fdir)) continue;
            foreach (var path in Directory.EnumerateFiles(fdir, "*.yml").OrderBy(p => p, StringComparer.Ordinal))
            {
                var rel = Rel(snap.Dir, path);
                var idFromName = Path.GetFileNameWithoutExtension(path);
                if (!pattern.IsMatch(idFromName))
                {
                    d.Add(new Diag(Severity.Error, "E_ID", rel, "", 0, $"ファイル名が ID の形ではありません（例 {form}）"));
                    continue;
                }
                snap.PresentIds.Add(idFromName);
                if (TryRead(snap, path) is not { } node) { snap.FileOf.TryAdd(idFromName, rel); continue; }
                switch (folder)
                {
                    case "features": Add(snap, LedgerCodec.ReadFeature(node, rel, d), snap.Features, idFromName, rel); break;
                    case "tests": Add(snap, LedgerCodec.ReadTestItem(node, rel, d), snap.TestItems, idFromName, rel); break;
                    case "changes": Add(snap, LedgerCodec.ReadChangeRequest(node, rel, d), snap.ChangeRequests, idFromName, rel); break;
                    default: Add(snap, LedgerCodec.ReadDiscussion(node, rel, d), snap.Discussions, idFromName, rel); break;
                }
            }
        }
        return snap;
    }

    static void Add<T>(LedgerSnapshot snap, T? entity, Dictionary<string, T> into, string idFromName, string rel) where T : Entity
    {
        snap.FileOf.TryAdd(idFromName, rel);
        if (entity is null) return;
        if (entity.Id != idFromName)
        {
            snap.Diags.Add(new Diag(Severity.Error, "E_ID", rel, "id", 0, $"ファイル名の ID（{idFromName}）と中の id（{entity.Id}）が違います"));
            return;
        }
        if (snap.FileOf.TryGetValue(entity.Id, out var other) && other != rel)
        {
            snap.Diags.Add(new Diag(Severity.Error, "E_ID", rel, "id", 0, $"同じ ID（{entity.Id}）のファイルが 2 つあります（{other}）"));
            return;
        }
        into[entity.Id] = entity;
    }

    static YNode? TryRead(LedgerSnapshot snap, string path)
    {
        var rel = Rel(snap.Dir, path);
        var d = snap.Diags;
        try
        {
            var bytes = SharedIo.ReadAllBytes(path);
            snap.FileHash[rel] = LedgerFileStore.HashOf(bytes);
            return YamlCodec.Parse(YamlCodec.ToText(bytes));
        }
        catch (YamlSyntaxException e)
        {
            d.Add(new Diag(Severity.Error, "E_YAML", rel, "", e.Line, "読めません: " + e.Message));
        }
        catch (IOException e)
        {
            d.Add(new Diag(Severity.Error, "E_YAML", rel, "", 0, "ファイルを開けません: " + e.Message));
        }
        return null;
    }

    /// <summary>書き込みの途中で残ったもの（journal・*.tmp）の報告（spec 03 §3.6.12 の最後の項目）。</summary>
    public static IEnumerable<Diag> Leftovers(string dir)
    {
        var journal = Path.Combine(dir, "journal");
        if (Directory.Exists(journal))
            foreach (var op in Directory.EnumerateDirectories(journal))
            {
                var name = Path.GetFileName(op);
                var committed = File.Exists(Path.Combine(op, "manifest.json"));
                yield return committed
                    ? new Diag(Severity.Warning, "W_JOURNAL", $"journal/{name}", "", 0, "確定済みで反映が終わっていない書き込みの記録があります（次の書き込み・起動時に反映されます。`trace check` からの反映は次の版で対応）")
                    : new Diag(Severity.Warning, "W_JOURNAL", $"journal/{name}", "", 0, "確定前に途切れた書き込みの記録があります（何も反映されていません。削除してかまいません）");
            }
        foreach (var tmp in Directory.EnumerateFiles(dir, "*.tmp", SearchOption.AllDirectories).Where(p => !Rel(dir, p).StartsWith("cache/", StringComparison.Ordinal)))
            yield return new Diag(Severity.Warning, "W_TMP", Rel(dir, tmp), "", 0, "書き込みの途中で残った一時ファイルです（削除してかまいません）");
    }
}
