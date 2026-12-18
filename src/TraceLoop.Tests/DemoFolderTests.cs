using TraceLoop.Bridge;

namespace TraceLoop.Tests;

/// <summary>0.83A [仮案-70]: <c>demo --ledger-dir</c> の置き場所の規則。他人のフォルダは消さない。</summary>
public class DemoFolderTests
{
    [Fact]
    public void Only_a_missing_an_empty_or_an_earlier_demo_folder_is_used()
    {
        var root = Directory.CreateTempSubdirectory("tl-demofolder-").FullName;
        try
        {
            // 無い → 使う（作るのは呼び出し側）
            var missing = Path.Combine(root, "missing");
            Assert.Null(DemoFolder.Prepare(missing));
            Assert.False(Directory.Exists(missing));
            // 空 → 使う
            var empty = Directory.CreateDirectory(Path.Combine(root, "empty")).FullName;
            Assert.Null(DemoFolder.Prepare(empty));
            // 前の demo（印あり）→ 中身を消して使う（2 回目の起動）
            var earlier = Directory.CreateDirectory(Path.Combine(root, "earlier")).FullName;
            DemoFolder.Mark(earlier);
            Directory.CreateDirectory(Path.Combine(earlier, "features"));
            File.WriteAllText(Path.Combine(earlier, "features", "F2611_001.yml"), "x");
            File.SetAttributes(Path.Combine(earlier, "features", "F2611_001.yml"), FileAttributes.ReadOnly);
            Assert.Null(DemoFolder.Prepare(earlier));
            Assert.Empty(Directory.EnumerateFileSystemEntries(earlier));
            // 印の無い中身のあるフォルダ → 断る・何も消さない
            var someone = Directory.CreateDirectory(Path.Combine(root, "someone")).FullName;
            File.WriteAllText(Path.Combine(someone, "keep.txt"), "mine");
            Assert.Contains("demo が作ったものでもありません", DemoFolder.Prepare(someone));
            Assert.True(File.Exists(Path.Combine(someone, "keep.txt")));
            // ファイル → 断る
            var file = Path.Combine(root, "a-file");
            File.WriteAllText(file, "x");
            Assert.Contains("ファイルが指定されました", DemoFolder.Prepare(file));
            Assert.True(File.Exists(file));
        }
        finally
        {
            foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
    }
}
