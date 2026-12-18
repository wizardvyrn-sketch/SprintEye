using System.Text;
using System.Windows;
using TraceLoop.Bridge;

namespace TraceLoop.App;

/// <summary>
/// 窓（WPF）が画面に提供する機能: Windows 標準のフォルダ・ファイルの選択、クリップボード、ファイルへの保存（spec 05 §5.9）。画面（WebView2）はパスを手入力せず、これで選ぶ。
/// ダイアログは窓の UI スレッドで出し、窓を持ち主にする。選んだパスは画面に返る（ログには書かない）。
/// </summary>
internal sealed class WpfHostServices(Window owner) : IHostServices
{
    Task<T> Ui<T>(Func<T> f) => owner.Dispatcher.InvokeAsync(f).Task;

    public Task<string?> PickFolderAsync(string purpose, CancellationToken ct) => Ui<string?>(() =>
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = purpose == "source" ? "ソースのあるフォルダを選んでください" : "フォルダを選んでください", Multiselect = false };
        return dlg.ShowDialog(owner) == true ? dlg.FolderName : null;
    });

    public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct) => Ui<IReadOnlyList<string>>(() =>
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = multi, CheckFileExists = true,
            Title = purpose == "package" ? "取り込みファイル（別の Claude が作ったもの）を選んでください" : "手作業で整理した資料を選んでください（複数選べます）",
            Filter = purpose == "package" ? "取り込みファイル (*.yml;*.yaml)|*.yml;*.yaml|すべてのファイル (*.*)|*.*" : "すべてのファイル (*.*)|*.*",
        };
        return dlg.ShowDialog(owner) == true ? dlg.FileNames : [];
    });

    public async Task<bool> CopyTextAsync(string text, CancellationToken ct)
    {
        // クリップボードは他のプログラムが使っていると失敗することがある。少し待って数回やり直す
        for (var i = 0; i < 5; i++)
        {
            var ok = await Ui(() =>
            {
                try { Clipboard.SetDataObject(text, true); return true; }
                catch (System.Runtime.InteropServices.ExternalException) { return false; }
            });
            if (ok) return true;
            await Task.Delay(100, ct);
        }
        return false;
    }

    public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct) => Ui<string?>(() =>
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = suggestedName, Filter = "テキスト (*.txt)|*.txt|すべてのファイル (*.*)|*.*", Title = "指示を保存します（UTF-8）" };
        if (dlg.ShowDialog(owner) != true) return null;
        File.WriteAllText(dlg.FileName, text, new UTF8Encoding(false));   // 文字化けしない UTF-8（PowerShell の「>」は使わない）
        return dlg.FileName;
    });
}

/// <summary>窓の自己検査の代役: ダイアログを出さず、決まったサンプルを「選んだ」ことにする（本物のダイアログは人が目で確かめる）。</summary>
internal sealed class SelfTestHost(string repoRoot, string work) : IHostServices
{
    public string? Copied { get; private set; }

    public Task<string?> PickFolderAsync(string purpose, CancellationToken ct) =>
        Task.FromResult<string?>(Path.Combine(repoRoot, "samples", "csharp-mini", "v1"));

    public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        if (purpose == "manual")
        {
            var md = Path.Combine(work, "開発タスク.md");
            File.WriteAllText(md, "# 開発タスク（自己検査）\n", new UTF8Encoding(false));
            return Task.FromResult<IReadOnlyList<string>>([md]);
        }
        // 台帳の root 名（既定 app）に合わせたサンプルの取り込みファイル
        var pkg = Path.Combine(work, "selftest-import.yml");
        File.WriteAllText(pkg, File.ReadAllText(Path.Combine(repoRoot, "samples", "import", "example-import.yml")).Replace("root: \"mini\"", "root: \"app\""), new UTF8Encoding(false));
        return Task.FromResult<IReadOnlyList<string>>([pkg]);
    }

    public Task<bool> CopyTextAsync(string text, CancellationToken ct) { Copied = text; return Task.FromResult(true); }

    public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct)
    {
        Directory.CreateDirectory(work);
        var p = Path.Combine(work, suggestedName);
        File.WriteAllText(p, text, new UTF8Encoding(false));
        return Task.FromResult<string?>(p);
    }
}

/// <summary>
/// 手順書の画像を作るときの窓の機能の代役。画面に出るパスに利用者名・個人のフォルダが入らないよう、短い決まった場所（C:\TraceLoopDemo。作れなければ一時フォルダ）に
/// サンプルのソースを複写して「選んだ」ことにする。取り込みファイルの検査は、1 回目はエラーのあるもの、2 回目からは正しいもの（エラー表示の画像のため）。
/// </summary>
internal sealed class ShotsHost(string repoRoot, string demo) : IHostServices
{
    int _pkgCalls;
    string Work => Path.Combine(demo, "work");
    string Src => Path.Combine(demo, "MiniApp");

    /// <summary>画像用の置き場所。C:\TraceLoopDemo を作れればそこ、だめなら一時フォルダ（パスに利用者名が出るので、人が目で確かめる）。</summary>
    public static string PickRoot()
    {
        foreach (var c in new[] { @"C:\TraceLoopDemo", Path.Combine(Path.GetTempPath(), "TraceLoopDemo") })
        {
            try
            {
                // 以前の画像作成の置き場所（印のファイルがあるものだけ）は作り直す。利用者の同名のフォルダは消さない
                if (Directory.Exists(c))
                {
                    if (!File.Exists(Path.Combine(c, ".traceloop-shots"))) continue;
                    Directory.Delete(c, true);
                }
                Directory.CreateDirectory(c);
                File.WriteAllText(Path.Combine(c, ".traceloop-shots"), "created by TraceLoop.exe shots; safe to delete");
                return c;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        throw new InvalidOperationException("画像用の作業フォルダを作れません");
    }

    public static void Cleanup(string demo) { try { Directory.Delete(demo, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(from).Where(d => Path.GetFileName(d) is not ("bin" or "obj"))) CopyTree(d, Path.Combine(to, Path.GetFileName(d)));
    }

    public Task<string?> PickFolderAsync(string purpose, CancellationToken ct)
    {
        if (!Directory.Exists(Src)) CopyTree(Path.Combine(repoRoot, "samples", "csharp-mini", "v1"), Src);
        return Task.FromResult<string?>(Src);
    }

    public Task<IReadOnlyList<string>> PickFilesAsync(string purpose, bool multi, CancellationToken ct)
    {
        Directory.CreateDirectory(Work);
        if (purpose == "manual") return Task.FromResult<IReadOnlyList<string>>([Path.Combine(Work, "開発タスク一覧.xlsx"), Path.Combine(Work, "影響個所メモ.md")]);
        var good = File.ReadAllText(Path.Combine(repoRoot, "samples", "import", "example-import.yml")).Replace("root: \"mini\"", "root: \"app\"");
        var first = _pkgCalls++ == 0;
        var text = first ? good.Replace("status: \"対応中\"", "status: \"完了\"").Replace("feature: \"memo-report\"", "feature: \"memo-rpt\"") : good;   // 1 回目: 使えない状態の語と、存在しない機能の参照
        var path = Path.Combine(Work, "MiniApp-import.yml");
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return Task.FromResult<IReadOnlyList<string>>([path]);
    }

    public Task<bool> CopyTextAsync(string text, CancellationToken ct) => Task.FromResult(true);

    public Task<string?> SaveTextAsync(string suggestedName, string text, CancellationToken ct)
    {
        Directory.CreateDirectory(Work);
        var p = Path.Combine(Work, suggestedName);
        File.WriteAllText(p, text, new UTF8Encoding(false));
        return Task.FromResult<string?>(p);
    }
}
