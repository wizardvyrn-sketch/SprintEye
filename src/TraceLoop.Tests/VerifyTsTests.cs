using System.Text.Json.Nodes;
using TraceLoop.Core.Analysis;
using TraceLoop.Core.Index;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>
/// 0.79A（拡張サイクルの段 B の入口、[仮案-65]）: TSX の画面と、画面からの要求の受け口（ブリッジ）を照合に入れる規則と、
/// StateScope の定義のフォルダから索引を作る <see cref="DefsIndex"/>。架空の小さな題材（メモの画面 Notes と、その受け口）。
/// SprintEye 自身の履歴での物差しは scripts/verify-self-regression.py。
/// </summary>
public class VerifyTsTests
{
    static readonly string[] Main = ["import { Root } from './root.tsx';", "render(<Root />);"];

    static readonly string[] Root =
    [
        "import { Notes } from './notes.tsx';",                                                    // 1
        "export function Root() {",                                                                // 2
        "  const [screen, setScreen] = useState('home');",                                         // 3
        "  return <div>",                                                                          // 4
        "    <button id=\"nav-notes\" onClick={() => setScreen('notes')}>n</button>",              // 5
        "    {screen === 'notes' && <Notes />}",                                                    // 6  条件つき: 起動からは辿らない
        "  </div>;",                                                                                // 7
        "}",                                                                                        // 8
    ];

    static readonly string[] Notes =
    [
        "const KINDS = ['a', 'b'];",                                                               // 1  ファイルの最上位（module）
        "export function Notes() {",                                                               // 2
        "  const list = useQuery('note.list', {});",                                               // 3
        "  const save = async () => {",                                                            // 4
        "    await run('note.add', { kind: KINDS[0] });",                                           // 5
        "  };",                                                                                     // 6
        "  return <ul id=\"notes\">",                                                               // 7
        "    {list.map((n) => <li key={n.id} id={'note-' + n.id}>{n.title}</li>)}",               // 8  動的な id
        "    <button id=\"act-save\" onClick={save}>s</button>",                                    // 9  処理は onClick={save}
        "  </ul>;",                                                                                 // 10
        "}",                                                                                        // 11
    ];

    static readonly string[] Bridge =
    [
        "class Handlers {",                                                                         // 1
        "  public static void Register(B b) {",                                                     // 2
        "    b.Register<E, R>(\"note.list\", Kind.Query, (_, p) => Run(() =>",                     // 3
        "      NoteStore.List()));",                                                                // 4
        "    // ---- 次の受け口 ----",                                                              // 5  前の受け口に入れない
        "    b.Register<E, R>(\"note.add\", Kind.Command, (_, p) => Run(() =>",                    // 6
        "      NoteStore.Add()));",                                                                 // 7
        "  }",                                                                                      // 8
        "}",                                                                                        // 9
        "static class NoteStore {",                                                                 // 10
        "  public static void List() { }",                                                          // 11
        "  public static void Add() { }",                                                           // 12
        "}",                                                                                        // 13
    ];

    // 0.82A [仮案-68]: 自己検査のような、画面の id を「参照する」だけのファイル（描画しない）。コメントの「4)」の括弧で関数が途中で終わらない
    static readonly string[] Check =
    [
        "export async function runCheck() {",                                                       // 1
        "  // 4) 保存する（再読込のあと）",                                                         // 2  コメントの ) は数えない
        "  click('#act-save');",                                                                    // 3  セレクタ: 属性ではない
        "  for (const id of ['act-save', 'notes']) see(id);",                                       // 4  配列の文字列: 属性ではない
        "  log(\"done (ok\");",                                                                     // 5  文字列の中の ( は数えない
        "}",                                                                                        // 6
        "",                                                                                         // 7
        "export const VERSION = 1;",                                                                // 8  ファイルの残り
    ];

    static AnalysisSymbol Fn(string sym, string file, int from, int to) => new(sym, "関数", "p", file, null, "v1:0", null, null, [from, to]);

    static AnalysisGraph Graph() => new(
        [Fn("M:Handlers.Register", "App/Bridge.cs", 2, 8), Fn("M:NoteStore.List", "App/Bridge.cs", 11, 11), Fn("M:NoteStore.Add", "App/Bridge.cs", 12, 12)],
        [], [new AnalysisCall("M:Handlers.Register", "M:NoteStore.List", "確実", "call", 1), new AnalysisCall("M:Handlers.Register", "M:NoteStore.Add", "確実", "call", 1)], [], []);

    static VerifySource Source() => new(
        new Dictionary<string, string[]>
        {
            ["App/Bridge.cs"] = Bridge, ["App/ui/src/main.tsx"] = Main, ["App/ui/src/root.tsx"] = Root, ["App/ui/src/notes.tsx"] = Notes,
            ["App/ui/src/check.ts"] = Check,
        },
        new Dictionary<string, string> { ["App/App.csproj"] = "<Project><PropertyGroup><AssemblyName>Fict.App</AssemblyName></PropertyGroup></Project>" });

    static JsonNode Index() => JsonNode.Parse("""
        {
          "format": "statescope-index/1",
          "terminals": [{
            "name": "app", "adapter": "uia", "launch": { "file": "Fict.App.exe" },
            "elements": [{ "key": "navNotes", "id": "nav-notes" }, { "key": "notes", "id": "notes" }, { "key": "note1", "id": "note-1" }, { "key": "save", "id": "act-save" }],
            "states": [
              { "name": "Home", "elements": ["navNotes"], "actions": [] },
              { "name": "NotesShown", "elements": ["notes", "note1"], "actions": [] }
            ],
            "forbidden": [], "events": [], "dialogs": []
          }],
          "constraints": [], "agreements": [],
          "scenarios": [
            { "id": "s-home", "launch": ["app"], "steps": [{ "on": "app", "reach": { "terminal": "app", "state": "Home" } }] },
            { "id": "s-nav", "launch": ["app"], "steps": [{ "on": "app", "ops": [{ "kind": "click", "element": "navNotes" }], "reach": { "terminal": "app", "state": "NotesShown" } }] },
            { "id": "s-save", "launch": ["app"], "steps": [
              { "on": "app", "ops": [{ "kind": "click", "element": "navNotes" }], "reach": { "terminal": "app", "state": "NotesShown" } },
              { "on": "app", "ops": [{ "kind": "click", "element": "save" }] } ] }
          ]
        }
        """)!;

    // 0.91A [仮案-82]: フックの中のコールバック（保存のときだけ動く）
    static readonly string[] Hooks =
    [
        "export function useSave() {",                                                              // 1
        "  const { client } = useApp();",                                                          // 2
        "  const run = useCallback(async (type, payload) => {",                                    // 3
        "    changed();",                                                                           // 4
        "  }, [client]);",                                                                          // 5
        "  const tick = useCallback(() => {",                                                       // 6
        "    beat();",                                                                              // 7
        "  }, []);",                                                                                // 8
        "  useEffect(tick, []);",                                                                   // 9  フックの中で渡す: 使えば動く
        "  return { run, tick };",                                                                  // 10
        "}",                                                                                        // 11
    ];

    static VerifyModel HookModel(string receive, string call)
    {
        var s = Source();
        var files = new Dictionary<string, string[]>(s.Files) { ["App/ui/src/hooks.tsx"] = Hooks };
        var notes = files["App/ui/src/notes.tsx"].ToArray();
        notes[2] = "  " + receive; notes[4] = "    " + call;
        notes[6] = "  return <ul id=\"notes\" title={t('実行 {run}', { run: 1 })}>";                 // 文字列と、同じ名前の鍵は「使う」ではない
        files["App/ui/src/notes.tsx"] = ["import { useSave } from './hooks.tsx';", .. notes];
        return VerifyEngine.Build(Index(), Graph(), s with { Files = files });
    }

    [Theory]
    [InlineData("const { run } = useSave();", "await run('note.add');", false)]
    [InlineData("const { run: exec, busy } = useSave();", "await exec('note.add');", false)]
    [InlineData("const s = useSave();", "await s.run('note.add');", true)]                         // 名前で受けていない: 多めに
    [InlineData("const { tick, ...rest } = useSave();", "await rest.run('note.add');", true)]
    public void A_callback_inside_a_hook_is_reached_only_where_its_name_is_used(string receive, string call, bool wide)
    {
        var m = HookModel(receive, call);
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/hooks.tsx|run" && u.Kind == "ts-in" && (u.Start, u.End) == (3, 5));
        Assert.Equal(wide ? ["s-nav", "s-save"] : ["s-save"], Plan(m, "App/ui/src/hooks.tsx|run"));
        Assert.Equal(["s-nav", "s-save"], Plan(m, "App/ui/src/hooks.tsx|useSave"));                 // フックそのものの変更は、使う画面すべて
        Assert.Equal(["s-nav", "s-save"], Plan(m, "App/ui/src/hooks.tsx|tick"));                    // useEffect に渡したものは、画面を出せば動く
    }

    static VerifyModel Edited(string[]? root = null, Func<string[], string[]>? notes = null)
    {
        var s = Source();
        var files = new Dictionary<string, string[]>(s.Files);
        if (root is not null) files["App/ui/src/root.tsx"] = root;
        if (notes is not null) files["App/ui/src/notes.tsx"] = notes(files["App/ui/src/notes.tsx"]);
        return VerifyEngine.Build(Index(), Graph(), s with { Files = files });
    }

    /// <summary>0.91A [仮案-82]: その場に書いた処理は操作で動く。id が同じ行に無ければ結べないので、多めに数える。</summary>
    [Theory]
    [InlineData("    <button id=\"act-save\" onClick={() => save()}>s</button>", false)]
    [InlineData("    <button id=\"act-save\" onClick={async (e) => { await save(); }}>s</button>", false)]
    [InlineData("    <button onClick={() => save()}>s</button>", true)]
    [InlineData("    <button id=\"act-save\" onClick={() => {", true)]                                 // この行で閉じない
    [InlineData("    <i id=\"act-save\">{save()}</i>", true)]                                        // 描くときに呼ぶ
    public void An_inline_handler_runs_with_the_operation(string line, bool wide)
    {
        var m = Edited(notes: n => { var x = n.ToArray(); x[8] = line.EndsWith("=> {") ? line + " save(); " : line; return x; });
        Assert.Equal(wide ? ["s-nav", "s-save"] : ["s-save"], Plan(m, "App/ui/src/notes.tsx|save"));
    }

    [Fact]
    public void A_nested_handler_of_another_component_with_the_same_name_is_not_the_one_called()
    {
        // Notes が受け取った go を呼ぶ。同じファイルの Other の中にも go がある
        var m = Edited(notes: n => [.. n[..2], "  go('x');", .. n[2..], "export function Other() {", "  const go = async () => {", "    x();", "  };", "  return go();", "}"]);
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/notes.tsx|go");
        Assert.Empty(Plan(m, "App/ui/src/notes.tsx|go"));
    }

    [Theory]
    [InlineData("&& (")]
    [InlineData("? (")]
    public void A_part_shown_after_a_line_that_ends_with_a_condition_is_conditional(string open)
    {
        var m = Edited(root: [.. Root[..5], "    {screen === 'notes' " + open, "      <Notes />", open == "? (" ? "    ) : null}" : "    )}", .. Root[6..]]);
        Assert.Equal(["s-nav", "s-save"], Plan(m, "App/ui/src/notes.tsx|Notes"));                   // s-home はメモの画面を出さない
    }

    static VerifyModel Model() => VerifyEngine.Build(Index(), Graph(), Source());
    static IReadOnlyList<string> Plan(VerifyModel m, params string[] units) => VerifyEngine.Assess(m, new VerifyChange("c", "", units), new Dictionary<string, RunSummary>()).Plan;

    [Fact]
    public void Tsx_functions_and_bridge_handlers_become_units_and_a_handler_ends_where_its_register_call_closes()
    {
        var m = Model();
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/notes.tsx|Notes" && u.Kind == "ts" && (u.Start, u.End) == (2, 11));
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/notes.tsx|save" && u.Kind == "ts-in" && (u.Start, u.End) == (4, 6));
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/notes.tsx|module" && u.Kind == "ts-top");
        var list = m.Units.Single(u => u.Name == "Bridge:note.list");
        Assert.Equal((3, 4), (list.Start, list.End));                                      // 5 行目のコメントは次の受け口の前（どちらにも入らない）
        Assert.Equal((6, 7), m.Units.Single(u => u.Name == "Bridge:note.add") is var a ? (a.Start, a.End) : default);
        // 画面の要求の文字列 → 受け口 → C# の Type.Method。受け口を持つ関数（Handlers.Register）から受け口の中の呼び出しへは辺にしない
        var save = m.Units.Single(u => u.Name == "save");
        Assert.Contains(m.Units.Single(u => u.Name == "Bridge:note.add"), m.Edges[save]);
        Assert.Equal("画面の要求 note.add", m.EdgeWhy[(save, m.Units.Single(u => u.Name == "Bridge:note.add"))]);
        Assert.Contains(m.Units.Single(u => u.Name == "NoteStore.Add"), m.Edges[m.Units.Single(u => u.Name == "Bridge:note.add")]);
        Assert.DoesNotContain(m.Units.Single(u => u.Name == "NoteStore.Add"), m.Edges.GetValueOrDefault(m.Units.Single(u => u.Name == "Handlers.Register")) ?? []);
        // onClick={save} は描画のときには動かない（Notes → save の辺は無い）。条件つきの <Notes /> も Root からの辺にしない
        var notes = m.Units.Single(u => u.Name == "Notes");
        Assert.DoesNotContain(save, m.Edges[notes]);
        Assert.DoesNotContain(notes, m.Edges.GetValueOrDefault(m.Units.Single(u => u.Name == "Root")) ?? []);
    }

    [Fact]
    public void Tsx_ids_link_literally_by_prefix_and_through_the_click_handler()
    {
        var m = Model();
        Assert.Equal(4, m.Stats.ElementsLinked);
        Assert.Equal("名前の文字列（確実）", m.ElementLinks[("app", "save")][m.Units.Single(u => u.Name == "Notes")]);
        Assert.Equal("イベントの処理（確実）", m.ElementLinks[("app", "save")][m.Units.Single(u => u.Name == "save")]);
        Assert.Equal("動的な id note-…（推定）", m.ElementLinks[("app", "note1")][m.Units.Single(u => u.Name == "Notes")]);
    }

    [Fact]
    public void A_function_ends_at_its_own_brace_and_id_references_are_not_element_links()
    {
        // 0.82A [仮案-68]: コメント・文字列の中の括弧は数えない（0.81A は「// 4)」で自己検査の関数が途中で終わった）
        var m = Model();
        Assert.Contains(m.Units, u => u.Id == "App/ui/src/check.ts|runCheck" && (u.Start, u.End) == (1, 6));
        // id を参照するだけの行（セレクタ・配列）は、要素を出す部品として結ばない（0.81A は自己検査がほぼ全要素に結ばれ、全シナリオを選んだ）
        var run = m.Units.Single(u => u.Name == "runCheck");
        Assert.DoesNotContain(run, m.ElementLinks[("app", "save")].Keys);
        Assert.DoesNotContain(run, m.ElementLinks[("app", "notes")].Keys);
        Assert.Empty(Plan(m, "App/ui/src/check.ts|runCheck"));
        Assert.True(VerifyEngine.TsIdAttr("<b id=\"act-save\">", "act-save"));
        Assert.True(VerifyEngine.TsIdAttr("<b id={'act-save'}>", "act-save"));
        Assert.True(VerifyEngine.TsIdAttr("{ id: 'act-save', x: 1 }", "act-save"));
        Assert.True(VerifyEngine.TsIdAttr("<b data-testid=\"act-save\">", "act-save"));
        Assert.True(VerifyEngine.TsIdAttr("<b id={on ? 'a' : 'act-save'}>", "act-save"));
        Assert.False(VerifyEngine.TsIdAttr("$('#act-save')", "act-save"));
        Assert.False(VerifyEngine.TsIdAttr("const ids = ['act-save'];", "act-save"));
        Assert.False(VerifyEngine.TsIdAttr("expect(text('act-save'))", "act-save"));
    }

    [Fact]
    public void Bracket_counting_skips_strings_and_line_comments()
    {
        Assert.Equal(0, VerifyEngine.BracketDelta("f(); // 4) x"));
        Assert.Equal(1, VerifyEngine.BracketDelta("if (a) { // }"));
        Assert.Equal(0, VerifyEngine.BracketDelta("s = \"(\" + '[' + `{`;"));
        Assert.Equal(0, VerifyEngine.BracketDelta("s = \"\\\"(\";"));                               // エスケープした引用符で文字列は終わらない
        Assert.Equal(-1, VerifyEngine.BracketDelta("}", "{", "}"));
        Assert.Equal(1, VerifyEngine.BracketDelta("run(() =>", "(", ")"));
        Assert.Equal(-1, VerifyEngine.BracketDelta("  <p>Don't stop</p>}"));                       // 地の文のアポストロフィは文字列にしない
        Assert.Equal(0, VerifyEngine.BracketDelta("f('a', x[0]);"));
    }

    [Fact]
    public void Top_lines_without_behaviour_are_not_counted_as_changes()
    {
        var top = new VUnit("a/model.ts", "module", 1, 99, "ts-top");
        Assert.True(VerifyEngine.InertTopLine(top, "import type { Feature } from './contract';"));
        Assert.True(VerifyEngine.InertTopLine(top, "// 注釈"));
        Assert.True(VerifyEngine.InertTopLine(top, "  "));
        Assert.True(VerifyEngine.InertTopLine(top, "};"));
        Assert.False(VerifyEngine.InertTopLine(top, "export const LIMIT = 3;"));
        Assert.False(VerifyEngine.InertTopLine(top, "importantFlag = from('x');"));
        Assert.False(VerifyEngine.InertTopLine(new VUnit("a/model.ts", "f", 1, 9, "ts"), "// 関数の中の注釈は従来どおり"));
    }

    [Fact]
    public void A_script_check_sees_everything_its_scenario_runs_and_says_it_is_inferred()
    {
        // 0.83A [仮案-69]: StateScope 1.61A の確認（check）。スクリプトの中身は見えないので、シナリオが実行する部品すべてに推定で結ぶ
        var idx = Index();
        idx["scenarios"]!.AsArray().Add(JsonNode.Parse("""{ "id": "s-check", "launch": ["app"], "steps": [{ "path": "1", "check": { "command": "db-ok", "pass": "exit0" } }] }"""));
        var m = VerifyEngine.Build(idx, Graph(), Source());
        var p = m.Points["check:s-check.1:db-ok"];
        Assert.Equal("確認", p.Kind);
        Assert.Contains(m.Units.Single(u => u.Name == "Root"), p.Units.Keys);
        Assert.Contains("推定", p.Units[m.Units.Single(u => u.Name == "Root")]);
        Assert.Contains("s-check", Plan(m, "App/ui/src/root.tsx|Root"));          // 起動で動く部品の変更: 確認のシナリオも流す
        Assert.DoesNotContain("s-check", Plan(m, "App/Bridge.cs|NoteStore.Add"));  // 実行しない部品は見ない
        // 確認の無い同じシナリオは、何も見ないので流さない（確認が選ぶ理由になっている）
        var bare = Index();
        bare["scenarios"]!.AsArray().Add(JsonNode.Parse("""{ "id": "s-check", "launch": ["app"], "steps": [{ "path": "1" }] }"""));
        Assert.DoesNotContain("s-check", Plan(VerifyEngine.Build(bare, Graph(), Source()), "App/ui/src/root.tsx|Root"));
    }

    [Fact]
    public void Defs_index_reads_checks_and_reports_unknown_step_keys()
    {
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-defs-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "scenarios")); Directory.CreateDirectory(Path.Combine(dir, "checks"));
            File.WriteAllText(Path.Combine(dir, "checks", "ledger.ps1"), "'True'");
            File.WriteAllText(Path.Combine(dir, "system.yaml"),
                "schema: 1\nname: fict\nterminals:\n  app: { adapter: uia, launch: { path: x/Fict.App.exe } }\ncommands:\n  ledger-ok: { run: 'powershell -NoProfile -File checks\\ledger.ps1 -Token abc' }\n");
            File.WriteAllText(Path.Combine(dir, "scenarios", "s.yaml"),
                "schema: 1\nsetup: { launch: [app] }\nsteps:\n  - { on: app, check: { command: ledger-ok, pass: \"true\", env: { X: \"1\" } }, later: 1 }\n");
            var r = DefsIndex.Build(dir);
            var step = r.Index["scenarios"]![0]!["steps"]![0]!;
            Assert.Equal(("ledger-ok", "true"), (step["check"]!["command"]!.GetValue<string>(), step["check"]!["pass"]!.GetValue<string>()));
            Assert.Equal(["checks/ledger.ps1"], r.Index["commands"]![0]!["files"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.DoesNotContain("abc", r.Index.ToJsonString());                                    // コマンド行・環境変数の値は入れない
            Assert.Contains(r.Notes, n => n.Contains("手順 1 の later は知らないキー", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(dir, "scenarios", "s.yaml"), "steps:\n  - { check: { command: nope } }\n");
            Assert.Contains("コマンド nope は system.yaml の commands にありません", Assert.Throws<DefsIndexException>(() => DefsIndex.Build(dir)).Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_change_runs_only_the_scenarios_that_show_or_operate_it()
    {
        var m = Model();
        Assert.Equal(["s-save"], Plan(m, "App/Bridge.cs|NoteStore.Add"));                            // 保存のボタンを押すシナリオだけ
        Assert.Equal(["s-save"], Plan(m, "App/ui/src/notes.tsx|save"));
        Assert.Equal(["s-nav", "s-save"], Plan(m, "App/ui/src/notes.tsx|Notes"));                     // 画面を出したシナリオ（起動だけの s-home は流さない）
        Assert.Equal(["s-nav", "s-save"], Plan(m, "App/ui/src/notes.tsx|module"));                    // 最上位の定数を使う画面
        Assert.Equal(["s-home", "s-nav", "s-save"], Plan(m, "App/ui/src/root.tsx|Root"));            // 外側の部品はどのシナリオでも動く
    }

    [Fact]
    public void Defs_index_reads_a_statescope_definition_folder_and_reports_what_it_left_out()
    {
        var dir = Path.Combine(Path.GetTempPath(), "traceloop-defs-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "screens")); Directory.CreateDirectory(Path.Combine(dir, "model")); Directory.CreateDirectory(Path.Combine(dir, "scenarios"));
            File.WriteAllText(Path.Combine(dir, "system.yaml"), "schema: 1\nname: fict\nterminals:\n  app:\n    adapter: uia\n    launch:\n      path: '${defs}/../bin/Fict.App.exe'\nconstraints:\n  - { name: c1 }\n");
            File.WriteAllText(Path.Combine(dir, "screens", "app.yaml"), "schema: 1\nterminal: app\nscreens:\n  - { id: Home, exists: [navNotes] }\nelements:\n  navNotes: { id: nav-notes }\n  save: { id: act-save }\n");
            File.WriteAllText(Path.Combine(dir, "model", "app.yaml"), "schema: 1\nterminals:\n  app:\n    states:\n      Home: { screen: Home, expect: { navNotes.text: \"x\", hdr.text: \"y\" } }\n    forbidden:\n      - { process: crashed }\n");
            File.WriteAllText(Path.Combine(dir, "scenarios", "s-save.yaml"), "schema: 1\ntitle: save\nsetup:\n  launch: [app]\nsteps:\n  - { on: app, reach: { state: Home } }\n  - { on: app, do: { type: { save: \"secret\" } } }\n  - { on: app, do: { click: save } }\n");
            var r = DefsIndex.Build(dir);
            Assert.Equal((1, 2, 1, 1), (r.Terminals, r.Elements, r.States, r.Scenarios));
            Assert.Equal("Fict.App.exe", r.Index["terminals"]![0]!["launch"]!["file"]!.GetValue<string>());
            var steps = r.Index["scenarios"]![0]!["steps"]!.AsArray();
            Assert.Equal(("type", "save"), (steps[1]!["ops"]![0]!["kind"]!.GetValue<string>(), steps[1]!["ops"]![0]!["element"]!.GetValue<string>()));
            Assert.DoesNotContain("secret", r.Index.ToJsonString());                                   // 入力の値は索引に入れない
            Assert.Contains(r.Notes, n => n.Contains("constraints", StringComparison.Ordinal));          // 入れなかったものは注意に
            Assert.Contains(r.Notes, n => n.Contains("要素 hdr", StringComparison.Ordinal));             // 定義に無い要素
            File.WriteAllText(Path.Combine(dir, "scenarios", "no-on.yaml"), "steps:\n  - { do: { click: save } }\n");
            var r2 = DefsIndex.Build(dir);
            Assert.Contains(r2.Notes, n => n.Contains("no-on.yaml の手順 1 は端末（on）が無い", StringComparison.Ordinal));
            Assert.Null(r2.Index["scenarios"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == "no-on")!["steps"]![0]!["ops"]);
            File.WriteAllText(Path.Combine(dir, "scenarios", "bad.yaml"), "steps:\n  - { on: other }\n");
            Assert.Contains("端末 other", Assert.Throws<DefsIndexException>(() => DefsIndex.Build(dir)).Message);
            Assert.Throws<DefsIndexException>(() => DefsIndex.Build(Path.Combine(dir, "nope")));
        }
        finally { Directory.Delete(dir, true); }
    }
}
