using System.Text.Json;
using System.Text.Json.Nodes;
using TraceLoop.Bridge;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Tests;

/// <summary>ワークフロー（台帳の作成 → 指示 → 検査 → 取り込み。spec 05 §5.9）を、窓なしで Bridge 経由で確かめる。</summary>
public class WorkflowTests
{
    sealed class FakeHost : IHostServices
    {
        public string? Folder; public List<string> Files = []; public string? Copied; public string? SavedName; public string? SavedText;
        public Task<string?> PickFolderAsync(string purpose, CancellationToken ct) => Task.FromResult(Folder);
        public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct) => Task.FromResult<IReadOnlyList<string>>(Files);
        public Task<bool> CopyTextAsync(string text, CancellationToken ct) { Copied = text; return Task.FromResult(true); }
        public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct) { SavedName = suggestedName; SavedText = text; return Task.FromResult<string?>("C:/x/" + suggestedName); }
    }

    sealed class Rig : IDisposable
    {
        public readonly string Base = Path.Combine(Path.GetTempPath(), "traceloop-wf-" + Guid.NewGuid().ToString("N")[..8]);
        public readonly List<JsonObject> Out = []; public readonly TraceLoop.Bridge.Bridge B; public readonly WorkflowEnv Env; public readonly FakeHost Host = new();
        public readonly List<string> Switched = []; readonly string _logs; public readonly TraceLog Log; int _n;
        public Rig(string? ledgerDir = null)
        {
            Directory.CreateDirectory(Base);
            _logs = Path.Combine(Base, "logs");
            Log = new TraceLog(_logs, TimeProvider.System, LogSource.App);
            B = new TraceLoop.Bridge.Bridge(s => { lock (Out) Out.Add(JsonNode.Parse(s)!.AsObject()); return Task.CompletedTask; }, Log, app: "test");
            Env = new WorkflowEnv { Host = Host, OnLedger = d => Switched.Add(d), LedgerDir = ledgerDir, User = "tester", LocalAppData = Path.Combine(Base, "local"), Log = Log };
            WorkflowHandlers.Register(B, Env);
        }
        public async Task Hello() => await B.HandleAsync(JsonSerializer.Serialize(new { id = "h", type = "hello", payload = new { contract = Contract.Version } }));
        public async Task<JsonObject> Call(string type, object? payload = null)
        {
            var id = "r" + ++_n;
            await B.HandleAsync(JsonSerializer.Serialize(new { id, type, payload = payload ?? new { } }));
            lock (Out) return Out.Last(m => m["id"]?.GetValue<string>() == id);
        }
        public static JsonNode R(JsonObject m) => m["ok"]!.GetValue<bool>() ? m["result"]! : throw new Xunit.Sdk.XunitException("error: " + m["error"]);
        public static string Code(JsonObject m) => m["error"]!["code"]!.GetValue<string>();
        public string LogText() => string.Join("\n", Directory.Exists(_logs) ? Directory.EnumerateFiles(_logs, "*.jsonl").SelectMany(f => TraceLog.ReadLinesShared(f)) : []);
        public void Dispose() { try { Directory.Delete(Base, true); } catch (IOException) { } }
    }

    static string Mini => Path.Combine(TestSupport.RepoRoot(), "samples", "csharp-mini", "v1");
    static string Sample => Path.Combine(TestSupport.RepoRoot(), "samples", "import", "example-import.yml");

    static async Task<string> CreateLedger(Rig t, string system = "MiniApp")
    {
        var r = Rig.R(await t.Call("wf.init", new { system, rootPath = Mini }));
        return r["ledger"]!.GetValue<string>();
    }

    [Fact]
    public async Task State_without_a_ledger_is_empty_and_lists_nothing_until_a_ledger_exists()
    {
        using var t = new Rig(); await t.Hello();
        var s = Rig.R(await t.Call("wf.state"));
        Assert.Null(s["ledger"]);
        Assert.Empty(s["ledgers"]!.AsArray());
        Assert.Equal(0, s["imported"]!["features"]!.GetValue<int>());
        Assert.Equal("E_NOT_FOUND", Rig.Code(await t.Call("wf.prompt", new { kind = "generate", manualFiles = new string[0], viewpoints = new string[0] })));   // 台帳が無い
    }

    [Fact]
    public async Task Init_creates_the_ledger_in_the_default_place_switches_to_it_and_state_lists_it()
    {
        using var t = new Rig(); await t.Hello();
        var dir = await CreateLedger(t);
        Assert.Equal(LedgerInit.DefaultDir("MiniApp", t.Env.LocalAppData), dir);
        Assert.Equal([dir], t.Switched);                                  // 台帳が決まったことが窓に伝わる（要求の登録し直し）
        Assert.True(LedgerLocator.IsLedger(dir));
        var s = Rig.R(await t.Call("wf.state"));
        Assert.Equal(("MiniApp", dir), (s["system"]!.GetValue<string>(), s["ledger"]!.GetValue<string>()));
        Assert.Equal("app", s["roots"]![0]!["name"]!.GetValue<string>());
        Assert.True(s["roots"]![0]!["reachable"]!.GetValue<bool>());
        Assert.Equal(dir, s["ledgers"]![0]!["dir"]!.GetValue<string>());
        // 同じ名前でもう一度は断る（上書きしない）。ソースの場所がなければ断る
        Assert.Equal("E_BAD_REQUEST", Rig.Code(await t.Call("wf.init", new { system = "MiniApp", rootPath = Mini })));
        var bad = await t.Call("wf.init", new { system = "Other", rootPath = Path.Combine(t.Base, "nope") });
        Assert.Equal("E_BAD_REQUEST", Rig.Code(bad));
        Assert.Contains("見つかりません", bad["error"]!["message"]!.GetValue<string>());
        Assert.Single(t.Switched);                                         // 失敗では切り替わらない
    }

    [Fact]
    public async Task Open_requires_a_ledger_folder_and_switches()
    {
        using var a = new Rig(); await a.Hello();
        var dir = await CreateLedger(a);
        using var t = new Rig(); await t.Hello();
        Assert.Equal("E_NOT_FOUND", Rig.Code(await t.Call("wf.open", new { dir = t.Base })));
        var r = Rig.R(await t.Call("wf.open", new { dir }));
        Assert.Equal("MiniApp", r["system"]!.GetValue<string>());
        Assert.Equal([dir], t.Switched);
        Assert.Equal(dir, t.Env.LedgerDir);
    }

    [Fact]
    public async Task Prompt_fills_the_ledger_values_manual_files_and_viewpoints_and_suggests_names()
    {
        using var t = new Rig(); await t.Hello(); await CreateLedger(t);
        var g = Rig.R(await t.Call("wf.prompt", new { kind = "generate", manualFiles = new[] { "開発タスク.xlsx" }, viewpoints = new[] { "帳票も見る", " " }, outFile = "x.yml" }));
        var text = g["text"]!.GetValue<string>();
        Assert.Contains("MiniApp", text); Assert.Contains("`開発タスク.xlsx`", text); Assert.Contains("帳票も見る", text); Assert.Contains("x.yml", text);
        Assert.Contains(Path.GetFullPath(Mini), text);                     // ソースの場所は台帳（local.yml）から
        Assert.DoesNotContain("{{", text);
        Assert.Equal(("prompt-generate.txt", "x.yml"), (g["fileName"]!.GetValue<string>(), g["outFile"]!.GetValue<string>()));
        var c = Rig.R(await t.Call("wf.prompt", new { kind = "check", manualFiles = new string[0], viewpoints = new string[0] }));
        Assert.Equal(("prompt-check.txt", "app-import.yml"), (c["fileName"]!.GetValue<string>(), c["outFile"]!.GetValue<string>()));
        Assert.Equal("E_INVALID_PAYLOAD", Rig.Code(await t.Call("wf.prompt", new { kind = "nope", manualFiles = new string[0], viewpoints = new string[0] })));
        // 別アカウント側でのソースの場所を指定できる
        var s = Rig.R(await t.Call("wf.prompt", new { kind = "generate", manualFiles = new string[0], viewpoints = new string[0], source = @"D:\other\Src" }));
        Assert.Contains(@"D:\other\Src", s["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Check_then_import_reports_diags_previews_what_will_be_added_and_writes_only_on_import()
    {
        using var t = new Rig(); await t.Hello();
        var dir = await CreateLedger(t);
        // サンプルの root は mini。台帳は app なので、エラーになる → 取り込めない
        var wrong = Path.Combine(t.Base, "wrong.yml");
        File.WriteAllText(wrong, File.ReadAllText(Sample).Replace("root: \"mini\"", "root: \"nosuch\""));
        var bad = Rig.R(await t.Call("wf.check", new { file = wrong }));
        Assert.False(bad["importable"]!.GetValue<bool>());
        Assert.True(bad["errors"]!.GetValue<int>() >= 1);
        Assert.Contains(bad["diags"]!.AsArray(), d => d!["severity"]!.GetValue<string>() == "error" && d["code"]!.GetValue<string>() == "E_REF");
        Assert.Empty(bad["created"]!.AsArray());
        var refuse = await t.Call("wf.import", new { file = wrong });
        Assert.Equal("E_BAD_REQUEST", Rig.Code(refuse));
        Assert.Empty(LedgerStore.Load(dir).Features);                      // 何も書かれていない

        // 正しい root 名に直したファイル
        var ok = Path.Combine(t.Base, "ok.yml");
        File.WriteAllText(ok, File.ReadAllText(Sample).Replace("root: \"mini\"", "root: \"app\""));
        var chk = Rig.R(await t.Call("wf.check", new { file = ok }));
        Assert.True(chk["importable"]!.GetValue<bool>());
        Assert.Equal((3, 2, 5, 1), (chk["contents"]!["features"]!.GetValue<int>(), chk["contents"]!["changes"]!.GetValue<int>(), chk["contents"]!["items"]!.GetValue<int>(), chk["contents"]!["questions"]!.GetValue<int>()));
        Assert.Equal(11, chk["created"]!.AsArray().Count);                // 機能 3・変更要求 2・アイテム 5・協議 1
        Assert.Empty(LedgerStore.Load(dir).Features);                      // 検査は書かない
        Assert.Contains(chk["diags"]!.AsArray(), d => d!["code"]!.GetValue<string>() == "I_IMPORT_COVERAGE");   // ソースに届くので照合・網羅も出る

        var imp = Rig.R(await t.Call("wf.import", new { file = ok }));
        Assert.Equal(11, imp["created"]!.AsArray().Count);
        var snap = LedgerStore.Load(dir);
        Assert.Equal((3, 2, 1), (snap.Features.Count, snap.ChangeRequests.Count, snap.Discussions.Count));
        Assert.DoesNotContain(LedgerValidator.Check(snap), d => d.Severity == Severity.Error);

        // 状態に取り込みの件数が出る。もう一度検査すると「すでにある」になる
        var s = Rig.R(await t.Call("wf.state"));
        Assert.Equal((3, 2, 5, 1), (s["imported"]!["features"]!.GetValue<int>(), s["imported"]!["changes"]!.GetValue<int>(), s["imported"]!["items"]!.GetValue<int>(), s["imported"]!["questions"]!.GetValue<int>()));
        var again = Rig.R(await t.Call("wf.check", new { file = ok }));
        Assert.Empty(again["created"]!.AsArray());
        Assert.True(again["skipped"]!.AsArray().Count >= 11);
        // ログには件数とファイル名だけ（内容は出ない）
        var log = t.LogText();
        Assert.Contains("import.package", log);
        Assert.DoesNotContain("メモの登録・検索", log);
        Assert.DoesNotContain("MemoService", log);
    }

    [Fact]
    public async Task Check_rejects_relative_paths_missing_files_broken_yaml_and_huge_files()
    {
        using var t = new Rig(); await t.Hello(); await CreateLedger(t);
        Assert.Equal("E_INVALID_PAYLOAD", Rig.Code(await t.Call("wf.check", new { file = "rel.yml" })));
        Assert.Equal("E_NOT_FOUND", Rig.Code(await t.Call("wf.check", new { file = Path.Combine(t.Base, "none.yml") })));
        var broken = Path.Combine(t.Base, "broken.yml");
        File.WriteAllText(broken, "format: [\n");
        var r = Rig.R(await t.Call("wf.check", new { file = broken }));
        Assert.False(r["importable"]!.GetValue<bool>());
        Assert.Contains(r["diags"]!.AsArray(), d => d!["code"]!.GetValue<string>() == "E_YAML");
        Assert.Null(r["contents"]);
        var huge = Path.Combine(t.Base, "huge.yml");
        using (var fs = File.Create(huge)) fs.SetLength(9 * 1024 * 1024);
        Assert.Equal("E_TOO_LARGE", Rig.Code(await t.Call("wf.check", new { file = huge })));
    }

    [Fact]
    public async Task Host_services_are_passed_through()
    {
        using var t = new Rig(); await t.Hello();
        t.Host.Folder = @"C:\src\App"; t.Host.Files = ["C:\\a.md", "C:\\b.xlsx"];
        Assert.Equal(@"C:\src\App", Rig.R(await t.Call("host.pick_folder", new { purpose = "source" }))["path"]!.GetValue<string>());
        Assert.Equal(2, Rig.R(await t.Call("host.pick_files", new { purpose = "manual", multi = true }))["paths"]!.AsArray().Count);
        Assert.True(Rig.R(await t.Call("host.copy", new { text = "指示" }))["done"]!.GetValue<bool>());
        Assert.Equal("指示", t.Host.Copied);
        Assert.Equal("C:/x/p.txt", Rig.R(await t.Call("host.save_text", new { suggestedName = "p.txt", text = "本文" }))["path"]!.GetValue<string>());
        t.Host.Folder = null;                                              // やめた
        Assert.Null(Rig.R(await t.Call("host.pick_folder", new { purpose = "source" }))["path"]);
    }
}
