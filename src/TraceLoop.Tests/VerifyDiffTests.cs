using System.Diagnostics;
using System.Text.Json.Nodes;
using TraceLoop.Cli;
using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>0.70A（FN-14）: git の差分の行を照合の変更にする（<c>trace verify check --diff</c>）。架空の小さな題材だけ。</summary>
public class VerifyDiffTests
{
    const string Sample = """
        diff --git a/src/A.cs b/src/A.cs
        index 1111111..2222222 100644
        --- a/src/A.cs
        +++ b/src/A.cs
        @@ -3 +3 @@ class A
        -    var g = r.GiveUpAfter;
        +    var g = (TimeSpan?)null;
        @@ -10,0 +11,2 @@ class A
        +    Log();
        +    Log();
        @@ -20,3 +21,0 @@ class A
        -    One();
        -    Two();
        -    Three();
        @@ -30,2 +28 @@ class A
        -    Keep();
        -    Drop();
        +    Kept();
        \ No newline at end of file
        diff --git a/old/Gone.cs b/old/Gone.cs
        deleted file mode 100644
        --- a/old/Gone.cs
        +++ /dev/null
        @@ -1,2 +0,0 @@
        -class Gone {
        -}
        diff --git a/New.cs b/New.cs
        new file mode 100644
        --- /dev/null
        +++ b/New.cs
        @@ -0,0 +1,2 @@
        +class New {
        +}
        diff --git "a/src/\346\227\245\346\234\254.cs" "b/src/\346\227\245\346\234\254.cs"
        --- "a/src/\346\227\245\346\234\254.cs"
        +++ "b/src/\346\227\245\346\234\254.cs"
        @@ -1,0 +1 @@
        +// x
        """;

    [Fact]
    public void Parses_added_rewritten_and_removed_lines_in_the_current_numbering()
    {
        var files = VerifyDiff.Parse(Sample.ReplaceLineEndings("\r\n"));   // 元の改行（チェックアウトで変わる）に関わらず CRLF の差分にする
        Assert.Equal(["src/A.cs", "old/Gone.cs", "New.cs", "src/日本.cs"], files.Select(f => f.Path));
        var a = files[0];
        Assert.Equal([3, 11, 12, 28], a.Lines);                              // 消しただけの所（-20,3 +21,0）は行に入れない
        Assert.Equal(new VerifyRemovedLine("src/A.cs:3", "    var g = r.GiveUpAfter;", true), a.Removed[0]);   // 書き換え: 今の 3 行の前の姿
        Assert.Equal(["src/A.cs:21", "src/A.cs:22"], a.Removed.Where(r => r.Text == "    One();").Select(r => r.At));   // 消しただけ: 前後の行
        Assert.All(a.Removed.Where(r => r.Text is "    One();" or "    Two();" or "    Three();"), r => Assert.False(r.Paired));
        Assert.Equal(new VerifyRemovedLine("src/A.cs:28", "    Keep();", true), a.Removed.Single(r => r.Text == "    Keep();"));
        Assert.Equal(new VerifyRemovedLine("src/A.cs:28", "    Drop();", false), a.Removed.Single(r => r.Text == "    Drop();"));   // 書き換えより多く消した行
        Assert.Equal([3, 11, 12, 21, 22, 28], VerifyDiff.Positions(a).Order());
        Assert.True(files[1].Deleted);
        Assert.Empty(files[1].Lines);
        Assert.Equal([1, 2], files[2].Lines);
        Assert.Equal([1], files[3].Lines);
        var ch = VerifyDiff.ToChange("k", "t", "2026-12-01", files);
        Assert.DoesNotContain(ch.Lines!, l => l.StartsWith("old/", StringComparison.Ordinal));   // 消したファイルは照合の外
        Assert.Contains("New.cs:2", ch.Lines!);
        Assert.Equal(a.Removed.Count, ch.Removed!.Count);
    }

    [Fact]
    public void A_deletion_at_the_top_of_a_file_marks_only_the_first_line()
    {
        var f = VerifyDiff.Parse("diff --git a/x.cs b/x.cs\n--- a/x.cs\n+++ b/x.cs\n@@ -1 +0,0 @@\n-using A;\n").Single();
        Assert.Empty(f.Lines);
        Assert.Equal([new VerifyRemovedLine("x.cs:1", "using A;")], f.Removed);
    }

    [Fact]
    public void Renames_and_binary_files_count_as_changed_files_without_lines()
    {
        var files = VerifyDiff.Parse("""
            diff --git a/a.cs b/b.cs
            similarity index 100%
            rename from a.cs
            rename to b.cs
            diff --git a/img.png b/img.png
            Binary files a/img.png and b/img.png differ
            diff --git a/old.png b/old.png
            deleted file mode 100644
            Binary files a/old.png and /dev/null differ
            """);
        Assert.Equal(["b.cs", "img.png", "old.png"], files.Select(f => f.Path));
        Assert.All(files.Take(2), f => { Assert.Empty(f.Lines); Assert.False(f.Deleted); });
        Assert.True(files[2].Deleted);
    }

    // ---------------------------------------------------------------- git と CLI（git が無い環境では飛ばす）

    static bool HasGit()
    {
        try { using var p = Process.Start(new ProcessStartInfo("git", "--version") { RedirectStandardOutput = true, RedirectStandardError = true }); p!.WaitForExit(); return p.ExitCode == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-C", dir, "-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEnd(); p.StandardOutput.ReadToEnd(); p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {err}");
    }

    /// <summary>git のオブジェクトは読み取り専用で、Windows ではそのままでは消せない。</summary>
    static void DeleteRepo(string dir)
    {
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    static readonly string[] Runner =
    [
        "class Runner {",                   // 1
        "  void WaitReach(Reach r) {",      // 2
        "    var g = r.GiveUpAfter;",       // 3
        "    Check(r);",                    // 4
        "  }",                              // 5
        "  void Check(Reach r) { }",        // 6
        "}",                                // 7
    ];

    /// <summary>道具（tool/Host）と、それを動かすシナリオ 2 本（slow は giveUpAfter を使う）。リポジトリの下のフォルダ sys を root にする。</summary>
    static (string Repo, string Root, string Analysis, string Index) Fixture()
    {
        var repo = Directory.CreateTempSubdirectory("tl-diff-").FullName;
        var root = Path.Combine(repo, "sys");
        Directory.CreateDirectory(Path.Combine(root, "tool", "Host"));
        File.WriteAllText(Path.Combine(root, "tool", "Host", "Host.csproj"), "<Project/>");
        File.WriteAllText(Path.Combine(root, "tool", "Host", "Runner.cs"), string.Join("\n", Runner) + "\n");
        File.WriteAllText(Path.Combine(repo, "README.md"), "x\n");
        Git(repo, "init", "-q");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "first");
        var analysis = Path.Combine(repo, "..", Path.GetFileName(repo) + "-analysis.json");
        File.WriteAllText(analysis, """
            { "schema": "analysis/1", "analyzer": { "id": "t", "version": "1", "engine": null, "fingerprint": null },
              "source": { "root": "sys", "vcs": "git", "rev": null, "tree": "x" }, "input": { "level": "良好", "calls": 1, "unresolved_calls": 0, "projects": [] },
              "symbols": [
                { "symbol": "M:Runner.WaitReach", "kind": "関数", "project": "Host", "file": "tool/Host/Runner.cs", "container": null, "hash": "v1:0", "tokens": null, "fp": null, "lines": [2, 5] },
                { "symbol": "M:Runner.Check", "kind": "関数", "project": "Host", "file": "tool/Host/Runner.cs", "container": null, "hash": "v1:0", "tokens": null, "fp": null, "lines": [6, 6] } ],
              "entries": [], "calls": [ { "from": "M:Runner.WaitReach", "to": "M:Runner.Check", "certainty": "確実", "kind": "call", "count": 1 } ], "data": [], "branches": [] }
            """);
        var index = Path.Combine(repo, "..", Path.GetFileName(repo) + "-index.json");
        File.WriteAllText(index, """
            { "format": "statescope-index/1",
              "terminals": [ { "name": "api", "adapter": "http", "elements": [], "states": [ { "name": "Up", "elements": [] } ], "forbidden": [], "events": [], "dialogs": [] } ],
              "constraints": [], "agreements": [],
              "scenarios": [
                { "id": "fast", "launch": ["api"], "steps": [ { "path": "1", "on": "api", "reach": { "terminal": "api", "state": "Up" } } ] },
                { "id": "slow", "launch": ["api"], "steps": [ { "path": "1", "on": "api", "reach": { "terminal": "api", "state": "Up", "giveUpAfter": "5s" } } ] } ] }
            """);
        return (repo, root, analysis, index);
    }

    static async Task<(int Code, string Out, string Err)> Run(string cwd, params string[] args)
    {
        var o = new StringWriter(); var e = new StringWriter();
        var code = await TraceApp.RunAsync(args, o, e, k => k == "TRACELOOP_LOG" ? "off" : null, cwd);
        return (code, o.ToString(), e.ToString());
    }

    static void Edit(string root, int line, string text)
    {
        var p = Path.Combine(root, "tool", "Host", "Runner.cs");
        var l = File.ReadAllText(p).Split('\n');
        l[line - 1] = text;
        File.WriteAllText(p, string.Join("\n", l));
    }

    [Fact]
    public async Task Lines_outside_every_unit_are_listed_not_dropped()
    {
        // 0.82A [仮案-68]: 部品に当てたファイルの中で、どの部品にも寄せない行（列挙型の中など）は「部品に当たらない行」として出す。括弧だけ・using の行は出さない
        if (!HasGit()) return;
        var (repo, root, analysis, index) = Fixture();
        try
        {
            Edit(root, 4, "    Check(r); Check(r);");
            File.AppendAllText(Path.Combine(root, "tool", "Host", "Runner.cs"), "using System;\nenum Mode {\n  Fast, Slow,\n}\n");
            var (c, o, e) = await Run(repo, ["verify", "check", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host", "--diff", "--json"]);
            Assert.True(c == TraceApp.Ok, e);
            var d = JsonNode.Parse(o)!["diff"]!;
            Assert.Equal(["tool/Host/Runner.cs:9", "tool/Host/Runner.cs:10"], d["unmatchedLines"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.Equal(0, d["inertLines"]!.GetValue<int>());
            var (_, t, _) = await Run(repo, ["verify", "check", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host", "--diff"]);
            Assert.Contains("部品に当たらない行（照合の外。列挙型・コンストラクタの無い型の欄など）: 2 行（tool/Host/Runner.cs:9, tool/Host/Runner.cs:10）", t);
            Assert.DoesNotContain("数えない行", t);
        }
        finally
        {
            DeleteRepo(repo);
            File.Delete(analysis); File.Delete(index);
        }
    }

    [Fact]
    public async Task Diff_of_the_working_tree_and_of_a_commit_becomes_one_change()
    {
        if (!HasGit()) return;
        var (repo, root, analysis, index) = Fixture();
        try
        {
            string[] common = ["verify", "check", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host"];
            // 変更なし
            var (c0, o0, _) = await Run(repo, [.. common, "--diff"]);
            Assert.Equal(TraceApp.Ok, c0);
            Assert.Contains("差分がありません（作業中の変更）", o0);
            // 作業中: giveUpAfter の行を書き換え（今の行から名前が消える）→ 前の姿で機能が分かり slow だけ。管理の外の新しいファイルも数える
            Edit(root, 3, "    var g = (TimeSpan?)null;");
            File.WriteAllText(Path.Combine(root, "notes.txt"), "n\n");
            var (c1, o1, e1) = await Run(repo, [.. common, "--diff", "--json"]);
            Assert.True(c1 == TraceApp.Ok, e1);
            var j = JsonNode.Parse(o1)!;
            Assert.Equal("作業中の変更", j["diff"]!["key"]!.GetValue<string>());
            Assert.Equal(2, j["diff"]!["files"]!.GetValue<int>());
            Assert.Equal(1, j["diff"]!["matched"]!.GetValue<int>());
            Assert.Equal(["notes.txt"], j["diff"]!["outside"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.Equal(["slow"], j["results"]![0]!["plan"]!.AsArray().Select(x => x!.GetValue<string>()));
            // コミットにして A^!: 題はコミットの題。plan は貼れる形
            File.Delete(Path.Combine(root, "notes.txt"));
            Git(repo, "commit", "-q", "-am", "drop give-up");
            var (c2, o2, _) = await Run(repo, [.. common, "--diff", "HEAD^!"]);
            Assert.Equal(TraceApp.Ok, c2);
            Assert.Contains("■ HEAD^! — drop give-up", o2);
            Assert.Contains("流す: slow", o2);
            // 機能に触れない行も変えたら絞らない
            Edit(root, 4, "    Check(r); Check(r);");
            var (c3, o3, _) = await Run(repo, ["verify", "plan", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host", "--diff"]);
            Assert.Equal(TraceApp.Ok, c3);
            Assert.Equal("statescope run <defs> --scenario fast,slow", o3.Trim());
            // コミットの後にまた変わったファイル: 0.86A からはその版を解析し直す。--no-reanalyze なら今の解析で、行がずれうると注意する
            var (_, o4, _) = await Run(repo, [.. common, "--diff", "HEAD^!", "--no-reanalyze"]);
            Assert.Contains("その版の後にも変わっています", o4);
            Assert.Contains("今の解析で照らしました（--no-reanalyze", o4);
            // 版の指定の誤り・作業ツリーの外
            var (c5, _, e5) = await Run(repo, [.. common, "--diff", "--output=x"]);
            Assert.Equal(TraceApp.Usage, c5);
            Assert.Contains("E_BAD_REQUEST", e5);
            var (c6, _, e6) = await Run(repo, [.. common, "--diff", "no-such-rev^!"]);
            Assert.Equal(TraceApp.Usage, c6);
            Assert.Contains("差分を読めません", e6);
        }
        finally
        {
            DeleteRepo(repo);
            File.Delete(analysis); File.Delete(index);
        }
    }

    [Fact]
    public async Task An_old_commit_is_matched_against_its_own_reanalysed_source()
    {
        // 0.86A [仮案-74]: 差分の新しい側の版が作業ツリーと違えば、その版を取り出して解析し直し、そのソースで照らす（行も部品もその版のもの）
        if (!HasGit()) return;
        var (repo, root, analysis, index) = Fixture();
        try
        {
            var before = Directory.EnumerateDirectories(Path.GetTempPath(), "traceloop-rev-*").Count();
            string[] common = ["verify", "check", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host"];
            Edit(root, 6, "  void Check(Reach r) { Log(r); }");
            var java = Path.Combine(root, "b", "Bridge.java");
            Directory.CreateDirectory(Path.GetDirectoryName(java)!);
            File.WriteAllText(java, "class Bridge {\n  void serve() {\n    reply(\"hello\", \"op\");\n  }\n}\n");
            Git(repo, "add", "-A");
            Git(repo, "commit", "-q", "-m", "log in check");
            // 最新のコミットと作業ツリーが同じなら、解析し直さない
            var (c0, o0, e0) = await Run(repo, [.. common, "--diff", "HEAD^!"]);
            Assert.True(c0 == TraceApp.Ok, e0);
            Assert.DoesNotContain("解析し直した版", o0);
            // そのあと上に 2 行足すと、今のファイルの 6 行目は WaitReach の中。その版の 6 行目は Check
            var p = Path.Combine(root, "tool", "Host", "Runner.cs");
            File.WriteAllText(p, "// a\n// b\n" + File.ReadAllText(p));
            File.WriteAllText(java, string.Concat(Enumerable.Repeat("// x\n", 6)) + File.ReadAllText(java));   // Java の関数は今のファイルでは 7 行目から
            Git(repo, "commit", "-q", "-am", "header");
            // 今の解析は今のファイルの行（WaitReach 4-7・Check 8）
            File.WriteAllText(analysis, File.ReadAllText(analysis).Replace("[2, 5]", "[4, 7]").Replace("[6, 6]", "[8, 8]"));
            var (c1, o1, e1) = await Run(repo, [.. common, "--diff", "HEAD~1^!"]);
            Assert.True(c1 == TraceApp.Ok, e1);
            Assert.Contains("解析し直した版: HEAD~1", o1);
            Assert.Contains("（今の解析は 良好）", o1);
            Assert.Contains("変えた部品: Runner.Check", o1);
            Assert.DoesNotContain("その版の後にも変わっています", o1);
            var (c2, o2, _) = await Run(repo, [.. common, "--diff", "HEAD~1^!", "--json"]);
            Assert.Equal(TraceApp.Ok, c2);
            var d = JsonNode.Parse(o2)!["diff"]!;
            Assert.Equal("HEAD~1", d["reanalyzed"]!["rev"]!.GetValue<string>());
            Assert.True(d["reanalyzed"]!["symbols"]!.GetValue<int>() >= 2);
            Assert.Empty(d["shifted"]!.AsArray());
            Assert.Empty(d["outside"]!.AsArray());                                   // Java の行もその版のファイルで関数に当たる
            // --no-reanalyze: 今の解析（--analysis の JSON）とファイルに当てる。ずれうると注意する
            var (c3, o3, _) = await Run(repo, [.. common, "--diff", "HEAD~1^!", "--no-reanalyze"]);
            Assert.Equal(TraceApp.Ok, c3);
            Assert.DoesNotContain("解析し直した版", o3);
            Assert.Contains("変えた部品: Runner.WaitReach", o3);                     // 今のファイルの 6 行目（その版の Check の行とはずれる）
            Assert.Contains("その版の後にも変わっています", o3);
            // 今のソースの変更と一緒には照らせない・--no-reanalyze は --diff と
            var (c4, _, e4) = await Run(repo, [.. common, "--diff", "HEAD~1^!", "--fn", "Runner.Check"]);
            Assert.Equal(TraceApp.Usage, c4);
            Assert.Contains("一緒には照らせません", e4);
            var (c5, _, e5) = await Run(repo, [.. common, "--fn", "Runner.Check", "--no-reanalyze"]);
            Assert.Equal(TraceApp.Usage, c5);
            Assert.Contains("--no-reanalyze は --diff と", e5);
            // verify plan も同じ（解析し直したことは標準エラーへ）
            var (c6, o6, e6) = await Run(repo, ["verify", "plan", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host", "--diff", "HEAD~1^!"]);
            Assert.Equal(TraceApp.Ok, c6);
            Assert.Contains("解析し直した版: HEAD~1", e6);
            Assert.StartsWith("statescope run", o6.Trim());
            // 一時のフォルダは残さない（実行の前後で数が増えない）
            Assert.Equal(before, Directory.EnumerateDirectories(Path.GetTempPath(), "traceloop-rev-*").Count());
        }
        finally
        {
            DeleteRepo(repo);
            File.Delete(analysis); File.Delete(index);
        }
    }

    [Fact]
    public async Task Flaky_runs_and_timing_are_shown_by_the_cli()
    {
        // 0.87A [仮案-75]: 流すシナリオの記録で判定が混ざれば「揺れている」。待ちを足した変更は「時間に依る変更」（繰り返しの回数を添える）
        if (!HasGit()) return;
        var (repo, root, analysis, index) = Fixture();
        var runs = Path.Combine(repo, "..", Path.GetFileName(repo) + "-runs");
        try
        {
            foreach (var (run, verdict) in new[] { ("r1", "review"), ("r2", "pass"), ("r3", "pass") })
            {
                Directory.CreateDirectory(Path.Combine(runs, run));
                File.WriteAllText(Path.Combine(runs, run, "verdicts.json"), $$"""{ "scenarios": [ { "id": "fast", "verdict": "{{verdict}}", "start": "2026-11-09T10:00" }, { "id": "slow", "verdict": "pass", "start": "2026-11-09T10:00" } ] }""");
            }
            Edit(root, 4, "    Check(r); Thread.Sleep(10);");
            var (c, o, e) = await Run(repo, ["verify", "check", "--analysis", analysis, "--index", index, "--source", root, "--harness", "tool/Host", "--runs", runs, "--diff", "--at", "2026-11-08"]);
            Assert.True(c == TraceApp.Ok, e);
            Assert.Contains("流す: fast slow", o);
            Assert.Contains("- 揺れている: fast 記録 3 回（変更の日から）: pass 2・review 1", o);
            Assert.DoesNotContain("揺れている: slow", o);
            Assert.Contains("- 時間に依る変更: Runner.WaitReach 待ち・時限・時刻・出来事の購読を含む: Runner.WaitReach（Thread.Sleep）。流すシナリオ（fast slow）を 10 回ほど繰り返して", o);
            Assert.Contains("記録（変更の日から）: fast 3 回・slow 3 回", o);
        }
        finally
        {
            DeleteRepo(repo); if (Directory.Exists(runs)) DeleteRepo(runs);
            File.Delete(analysis); File.Delete(index);
        }
    }

    [Fact]
    public void Extract_writes_the_revision_of_the_root_folder_only()
    {
        if (!HasGit()) return;
        var (repo, root, analysis, index) = Fixture();
        var dest = Directory.CreateTempSubdirectory("tl-x-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "tool", "Host", "Runner.cs"), "changed\n");
            Assert.True(VerifyDiff.DiffersFromWorkTree(root, "HEAD"));
            var n = VerifyDiff.Extract(root, "HEAD", Path.Combine(dest, "t"), out var err);
            Assert.True(n == 2, err);                                                     // Host.csproj と Runner.cs（README.md は root の外）
            Assert.StartsWith("class Runner {", File.ReadAllText(Path.Combine(dest, "t", "tool", "Host", "Runner.cs")));
            Assert.Null(VerifyDiff.Extract(root, "no-such-rev", Path.Combine(dest, "u"), out var err2));
            Assert.Contains("git archive", err2);
            Assert.Null(VerifyDiff.Extract(root, "--output=x", Path.Combine(dest, "v"), out _));
        }
        finally
        {
            DeleteRepo(repo); DeleteRepo(dest);
            File.Delete(analysis); File.Delete(index);
        }
    }
}
