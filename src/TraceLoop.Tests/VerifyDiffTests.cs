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
            // コミットの後にまた変わったファイルは、行がずれうると注意する
            var (_, o4, _) = await Run(repo, [.. common, "--diff", "HEAD^!"]);
            Assert.Contains("その版の後にも変わっています", o4);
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
}
