using TraceLoop.Core.Verify;

namespace TraceLoop.Tests;

/// <summary>中身の無い変更（版番号だけ・空白だけ。C、[仮案-62]）の判定。依存パッケージの版は含めない。</summary>
public class TrivialChangeTests
{
    static TrivialKind K(string[] removed, string[] added) => TrivialChange.Classify(removed, added);

    [Fact]
    public void A_version_constant_bump_is_version_only_including_letters_and_four_parts()
    {
        Assert.Equal(TrivialKind.VersionOnly, K(["public const string Version = \"0.73B\";"], ["public const string Version = \"0.74A\";"]));
        Assert.Equal(TrivialKind.VersionOnly, K(["[assembly: AssemblyVersion(\"1.2.3.4\")]"], ["[assembly: AssemblyVersion(\"1.2.3.5\")]"]));
        Assert.Equal(TrivialKind.VersionOnly, K(["// v1.9", "x = \"2.0\";"], ["// v1.10", "x = \"2.1\";"]));
    }

    [Fact]
    public void Package_versions_and_other_edits_are_content_changes()
    {
        Assert.Equal(TrivialKind.None, K(["<PackageReference Include=\"X\" Version=\"1.2.3\" />"], ["<PackageReference Include=\"X\" Version=\"1.2.4\" />"]));
        Assert.Equal(TrivialKind.None, K(["  \"left-pad\": \"^1.2.3\","], ["  \"left-pad\": \"^1.3.0\","]));
        Assert.Equal(TrivialKind.None, K(["requests==2.31.0"], ["requests==2.32.0"]));
        Assert.Equal(TrivialKind.None, K(["x = 1.5;"], ["x = 2.5 + y;"]));                       // 版番号以外も変わっている
        Assert.Equal(TrivialKind.None, K(["a"], ["a", "b"]));                                    // 行数が違う
        Assert.Equal(TrivialKind.None, K([], ["var x = 1;"]));                                   // 足しただけ
        Assert.Equal(TrivialKind.None, K(["Version 0.73B"], ["Release notes"]));                 // 版番号を伏せても一致しない
    }

    [Fact]
    public void Whitespace_only_changes_include_blank_line_and_indent_changes()
    {
        Assert.Equal(TrivialKind.WhitespaceOnly, K(["    var a = 1;"], ["\tvar a = 1;"]));
        Assert.Equal(TrivialKind.WhitespaceOnly, K(["a;", "", "b;"], ["a;", "b;"]));
        Assert.Equal(TrivialKind.WhitespaceOnly, K([""], []));
    }

    [Fact]
    public void A_file_is_trivial_only_when_every_hunk_is_and_a_parsed_diff_carries_the_kind()
    {
        Assert.Equal(TrivialKind.None, TrivialChange.ClassifyFile([]));
        Assert.Equal(TrivialKind.VersionOnly, TrivialChange.ClassifyFile([(["v 1.0"], ["v 1.1"]), (["  a"], ["a"])]));
        Assert.Equal(TrivialKind.None, TrivialChange.ClassifyFile([(["v 1.0"], ["v 1.1"]), (["f()"], ["g()"])]));
        var diff = "diff --git a/src/AppInfo.cs b/src/AppInfo.cs\n--- a/src/AppInfo.cs\n+++ b/src/AppInfo.cs\n@@ -3 +3 @@\n-    const string V = \"0.73B\";\n+    const string V = \"0.74A\";\n"
                 + "diff --git a/src/Logic.cs b/src/Logic.cs\n--- a/src/Logic.cs\n+++ b/src/Logic.cs\n@@ -5 +5 @@\n-    return a;\n+    return b;\n"
                 + "diff --git a/src/Fmt.cs b/src/Fmt.cs\n--- a/src/Fmt.cs\n+++ b/src/Fmt.cs\n@@ -2,2 +2 @@\n-x;\n-\n+x;\n";
        var files = VerifyDiff.Parse(diff);
        Assert.Equal([TrivialKind.VersionOnly, TrivialKind.None, TrivialKind.WhitespaceOnly], files.Select(f => f.Trivial));
        // 新しいファイル・名前だけ変えたファイルは判定しない
        var created = VerifyDiff.Parse("diff --git a/n.cs b/n.cs\nnew file mode 100644\n--- /dev/null\n+++ b/n.cs\n@@ -0,0 +1 @@\n+v 1.0\n");
        Assert.Equal(TrivialKind.None, created[0].Trivial);
    }
}
