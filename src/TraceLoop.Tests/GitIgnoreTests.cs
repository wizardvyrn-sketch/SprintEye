using System.Diagnostics;
using TraceLoop.Core.Index;

namespace TraceLoop.Tests;

/// <summary>git の無視の指定を解析の除外に足す（I、[仮案-64]）。</summary>
public class GitIgnoreTests
{
    static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-C", dir, "-c", "user.email=t@example.com", "-c", "user.name=t" }.Concat(args)) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
    }

    [Fact]
    public void Ignored_files_and_folders_become_exclude_globs_and_tracked_or_already_excluded_ones_do_not()
    {
        var d = Path.Combine(Path.GetTempPath(), "traceloop-gi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(d, "out", "sub")); Directory.CreateDirectory(Path.Combine(d, "bin")); Directory.CreateDirectory(Path.Combine(d, "src"));
        File.WriteAllText(Path.Combine(d, ".gitignore"), "out/\n*.gen.cs\nbin/\ntracked-but-ignored.cs\n");
        File.WriteAllText(Path.Combine(d, "out", "sub", "a.cs"), "class A{}");
        File.WriteAllText(Path.Combine(d, "bin", "b.cs"), "class B{}");
        File.WriteAllText(Path.Combine(d, "src", "x.gen.cs"), "class X{}");
        File.WriteAllText(Path.Combine(d, "src", "keep.cs"), "class K{}");
        File.WriteAllText(Path.Combine(d, "tracked-but-ignored.cs"), "class T{}");
        Git(d, "init", "-q");
        Git(d, "add", "-f", "tracked-but-ignored.cs", ".gitignore", "src/keep.cs");
        Git(d, "commit", "-q", "-m", "x");

        var r = GitIgnore.Extra(d, ["**/bin/**"]);                 // bin は既存の除外が持つ
        Assert.Null(r.Note);
        Assert.Contains("out/**", r.Globs);
        Assert.Contains("src/x.gen.cs", r.Globs);
        Assert.DoesNotContain(r.Globs, g => g.StartsWith("bin"));            // 既存の除外に当たる → 足さない
        Assert.DoesNotContain(r.Globs, g => g.Contains("keep.cs") || g.Contains("tracked"));   // 版の管理に載っているものは除かない
        var gs = new GlobSet(["**/bin/**", .. r.Globs]);
        Assert.True(gs.IsMatch("out/sub/a.cs"));
        Assert.False(gs.IsMatch("src/keep.cs"));
    }

    [Fact]
    public void A_folder_that_is_not_a_git_work_tree_reports_why_instead_of_silently_adding_nothing()
    {
        var d = Path.Combine(Path.GetTempPath(), "traceloop-gi-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(d);
        var r = GitIgnore.Extra(d, []);
        Assert.Empty(r.Globs);
        Assert.Contains("読めませんでした", r.Note);
    }
}
