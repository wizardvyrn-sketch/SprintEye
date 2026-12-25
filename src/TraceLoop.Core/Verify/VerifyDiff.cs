using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace TraceLoop.Core.Verify;

/// <summary>差分の 1 ファイル: 今の版での変えた行（足した・変えた行。消しただけの所は前後の行）と、消した行の文字列。</summary>
/// <param name="Path">root からの相対（'/' 区切り）。消したファイルは前の版の名前。</param>
/// <param name="Deleted">ファイルを消した（今の版に無い。部品にならない）。</param>
/// <param name="Untracked">git の管理の外の新しいファイル（全部の行が変えた行）。</param>
public sealed record DiffFile(string Path, IReadOnlyList<int> Lines, IReadOnlyList<VerifyRemovedLine> Removed, bool Deleted = false, bool Untracked = false, TrivialKind Trivial = TrivialKind.None);

/// <summary>
/// 0.70A（FN-14）: git の差分（行）を照合の変更にする（<c>trace verify check --diff</c>）。git CLI で読むだけ（書かない・外へ送らない）。
/// 差分は <c>git diff -U0</c> の形を読む。ファイルの名前は root からの相対（<c>--relative</c>）。
/// </summary>
public static partial class VerifyDiff
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex Hunk();

    /// <summary>
    /// <c>git diff -U0 --src-prefix=a/ --dst-prefix=b/</c> の出力を読む（純粋）。足した・書き換えた行は今の版の行番号で Lines に。
    /// 消した行の文字列は Removed に: 書き換え（<c>-a,b +c,d</c>、d &gt; 0）の i 番目の消した行は今の c+i 行の前の姿（Paired。i が d 以上なら
    /// 消しただけの行として c+d-1 に）。消しただけの所（<c>+c,0</c>）の行は前後の行 c と c+1 の両方に付ける（関数をまるごと消したときは隣を拾うが、取りこぼしよりよい）。
    /// </summary>
    public static List<DiffFile> Parse(string diff)
    {
        var files = new List<DiffFile>();
        string? oldPath = null, newPath = null; List<int>? lines = null; List<VerifyRemovedLine>? removed = null;
        int newStart = 0, newCount = 0, removedInHunk = 0; bool inHunk = false;
        var hunks = new List<(IReadOnlyList<string> Removed, IReadOnlyList<string> Added)>();
        List<string>? hunkRemoved = null, hunkAdded = null;
        void CloseHunk() { if (hunkRemoved is not null) hunks.Add((hunkRemoved, hunkAdded!)); hunkRemoved = hunkAdded = null; }
        void Flush()
        {
            if (lines is null) return;
            CloseHunk();
            if (newPath is not null) files.Add(new DiffFile(newPath, lines.Distinct().Order().ToList(), removed!, Trivial: oldPath is not null && oldPath == newPath ? TrivialChange.ClassifyFile(hunks) : TrivialKind.None));
            else if (oldPath is not null) files.Add(new DiffFile(oldPath, [], [], Deleted: true));
            lines = null; removed = null; hunks.Clear();
        }
        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (line.StartsWith("diff --git ", StringComparison.Ordinal)) { Flush(); oldPath = newPath = null; lines = []; removed = []; inHunk = false; continue; }
            if (lines is null) continue;
            if (!inHunk && line.StartsWith("--- ", StringComparison.Ordinal)) { oldPath = PathOf(line[4..], "a/"); continue; }
            if (!inHunk && line.StartsWith("+++ ", StringComparison.Ordinal)) { newPath = PathOf(line[4..], "b/"); continue; }
            // 中身の差分の無いもの（名前だけ変えた・バイナリ）も「変えたファイル」に数える（部品にはならない）
            if (!inHunk && line.StartsWith("rename from ", StringComparison.Ordinal)) { oldPath = PathOf(line[12..], ""); continue; }
            if (!inHunk && line.StartsWith("rename to ", StringComparison.Ordinal)) { newPath = PathOf(line[10..], ""); continue; }
            if (!inHunk && line.StartsWith("Binary files ", StringComparison.Ordinal) && line.EndsWith(" differ", StringComparison.Ordinal)
                && line.LastIndexOf(" and ", StringComparison.Ordinal) is var and && and > 13)
            {
                oldPath = PathOf(line[13..and], "a/");
                newPath = PathOf(line[(and + 5)..^7], "b/");
                continue;
            }
            if (line.StartsWith("@@", StringComparison.Ordinal) && Hunk().Match(line) is { Success: true } h)
            {
                CloseHunk();
                hunkRemoved = []; hunkAdded = [];
                inHunk = true; removedInHunk = 0;
                newStart = int.Parse(h.Groups[3].Value);
                newCount = h.Groups[4].Success ? int.Parse(h.Groups[4].Value) : 1;
                if (newPath is not null) for (var k = 0; k < newCount; k++) lines.Add(newStart + k);
                continue;
            }
            if (inHunk && line.StartsWith('+') && !line.StartsWith("+++ ", StringComparison.Ordinal)) hunkAdded?.Add(line[1..]);
            if (!inHunk || newPath is null || !line.StartsWith('-')) continue;
            var text = line[1..];
            hunkRemoved?.Add(text);
            if (newCount > 0)
            {
                var paired = removedInHunk < newCount;
                removed!.Add(new VerifyRemovedLine($"{newPath}:{newStart + Math.Min(removedInHunk, newCount - 1)}", text, paired));
            }
            else
            {
                // 消しただけ: 今の版の newStart 行の後ろ（newStart = 0 はファイルの先頭）
                if (newStart >= 1) removed!.Add(new VerifyRemovedLine($"{newPath}:{newStart}", text));
                removed!.Add(new VerifyRemovedLine($"{newPath}:{newStart + 1}", text));
            }
            removedInHunk++;
        }
        Flush();
        return files;
    }

    /// <summary>"a/path" や "/dev/null"、"\"a/quoted path\"" から root からの相対の名前を取る。/dev/null は null。</summary>
    static string? PathOf(string s, string prefix)
    {
        var t = s.TrimEnd();
        var tab = t.IndexOf('\t');
        if (tab >= 0) t = t[..tab];
        if (t == "/dev/null") return null;
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"') t = Unquote(t[1..^1]);
        return t.StartsWith(prefix, StringComparison.Ordinal) ? t[prefix.Length..] : t;
    }

    /// <summary>git の C 形式の引用（\" \\ \t \n と 8 進の \ooo = UTF-8 のバイト）を戻す。</summary>
    static string Unquote(string s)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 1 >= s.Length) { bytes.AddRange(Encoding.UTF8.GetBytes(s[i].ToString())); continue; }
            var n = s[++i];
            if (n is >= '0' and <= '7' && i + 2 < s.Length) { bytes.Add(Convert.ToByte(s.Substring(i, 3), 8)); i += 2; }
            else bytes.Add((byte)(n switch { 't' => '\t', 'n' => '\n', 'r' => '\r', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', _ => n }));
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    /// <summary>ファイルの中の変えた所の行（今の版の行番号。消しただけの所はその前後）。</summary>
    public static IEnumerable<int> Positions(DiffFile f) =>
        f.Lines.Concat(f.Removed.Select(r => int.TryParse(r.At[(r.At.LastIndexOf(':') + 1)..], out var n) ? n : 0).Where(n => n > 0)).Distinct();

    /// <summary>差分のファイルを照合の変更にする。部品になる行だけでなく全部の行を渡す（部品に当てるのは照合の側）。</summary>
    public static VerifyChange ToChange(string key, string title, string? at, IReadOnlyList<DiffFile> files) =>
        new(key, title, [], files.Where(f => !f.Deleted).SelectMany(f => f.Lines.Select(l => $"{f.Path}:{l}")).ToList(), at,
            Removed: files.Where(f => !f.Deleted).SelectMany(f => f.Removed).ToList(),
            Files: files.Where(f => f.Deleted && !f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToList(),   // 消した C# は、呼び出し元の変更で見える
            VersionOnly: files.Where(f => f.Trivial == TrivialKind.VersionOnly).Select(f => f.Path).ToList());

    /// <summary>
    /// git で差分を読む（読むだけ）。版の形: 空（作業中の変更 = HEAD と作業ツリー。管理の外の新しいファイルも）、<c>A</c>（A と作業ツリー）、
    /// <c>A..B</c>・<c>A...B</c>、<c>A^!</c>（A のコミットだけ）。endRev は差分の新しい側の版（作業ツリーなら null）。
    /// <paramref name="dir"/> は root のフォルダ（リポジトリの下のフォルダでもよい。名前はそこからの相対）。
    /// rev が空なら HEAD と作業ツリー（索引に載せたものも）に、管理の外の新しいファイルを足す。失敗は error に理由（git が無い・作業ツリーでない・版が無い）。
    /// </summary>
    public static List<DiffFile>? Read(string dir, string? rev, out string? error, out string? endRev)
    {
        error = null; endRev = null;
        var r = string.IsNullOrWhiteSpace(rev) ? null : rev.Trim();
        if (r is not null && (r.StartsWith('-') || r.Any(char.IsWhiteSpace))) { error = $"版の指定が不正です: {r}"; return null; }
        if (Git(dir, ["rev-parse", "--is-inside-work-tree"], out var e0) is null) { error = $"git の作業ツリーではないか、git がありません（{e0}）"; return null; }
        var args = new List<string> { "diff", "-U0", "--no-color", "--no-ext-diff", "--relative", "--src-prefix=a/", "--dst-prefix=b/" };
        args.Add(r ?? "HEAD");
        args.Add("--");
        var diff = Git(dir, args, out var e1);
        if (diff is null) { error = $"git diff が失敗しました（{e1}）"; return null; }
        var files = Parse(diff);
        if (r is null)
        {
            var others = Git(dir, ["ls-files", "--others", "--exclude-standard", "-z"], out _) ?? "";
            foreach (var f in others.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                var p = System.IO.Path.Combine(dir, f);
                if (!File.Exists(p)) continue;
                // 部品になりうるファイル（.cs・.html）だけ中を読む。ほかは「変えたファイル」に数えるだけ
                var n = f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? File.ReadAllText(p).Split('\n').Length : 0;
                files.Add(new DiffFile(f.Replace('\\', '/'), Enumerable.Range(1, n).ToList(), [], Untracked: true));
            }
        }
        endRev = r is null ? null : r.EndsWith("^!", StringComparison.Ordinal) ? r[..^2] : r.Contains("..") ? (r[(r.LastIndexOf("..", StringComparison.Ordinal) + 2)..] is { Length: > 0 } b ? b.TrimStart('.') : "HEAD") : null;
        return files;
    }

    /// <summary>版 rev の後に（作業ツリーまでに）また変わったファイル。行は今のファイルに当てるので、これらは行がずれうる。読めなければ空。</summary>
    public static List<string> ChangedSince(string dir, string rev, IReadOnlyList<string> files)
    {
        if (files.Count == 0) return [];
        var o = Git(dir, [.. new[] { "diff", "--name-only", "--relative", rev, "--" }, .. files], out _);
        return o is null ? [] : o.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    /// <summary>
    /// 0.86A [仮案-74]: root の下の、管理しているファイルが版 rev と作業ツリーで違うか（違えば、その版の差分の行を今の解析で照らすとずれうる）。
    /// 読めなければ null（呼び出し側が理由を出す）。管理の外の新しいファイルは数えない。
    /// </summary>
    public static bool? DiffersFromWorkTree(string dir, string rev)
    {
        var o = Git(dir, ["diff", "--name-only", "--relative", rev, "--"], out _);
        return o is null ? null : o.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length > 0;
    }

    /// <summary>
    /// 0.86A [仮案-74]: 版 rev の root のフォルダの中身を dest に取り出す（<c>git archive rev:&lt;root の位置&gt;</c>。リポジトリには何も書かない）。
    /// 取り出したファイルの数。失敗は null と error に理由。
    /// </summary>
    public static int? Extract(string dir, string rev, string dest, out string? error)
    {
        error = null;
        if (rev.StartsWith('-') || rev.Any(char.IsWhiteSpace)) { error = $"版の指定が不正です: {rev}"; return null; }
        var prefix = Git(dir, ["rev-parse", "--show-prefix"], out var e0);
        if (prefix is null) { error = $"root の位置を読めません（{e0}）"; return null; }
        var top = Git(dir, ["rev-parse", "--show-toplevel"], out var e1);
        if (top is null) { error = $"リポジトリの最上位を読めません（{e1}）"; return null; }
        var treeish = $"{rev}:{prefix.Trim().TrimEnd('/')}";
        try
        {
            // 下のフォルダで git archive を動かすと、そのフォルダで更に絞る（rev:prefix の木には prefix が無いので空になる）。最上位で動かす
            var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in new[] { "-c", "core.quotepath=false", "-C", top.Trim(), "archive", "--format=tar", treeish }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) { error = "git を起動できません"; return null; }
            var errTask = p.StandardError.ReadToEndAsync();
            using var tar = new MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(tar);
            if (!p.WaitForExit(120000)) { try { p.Kill(); } catch (InvalidOperationException) { } error = "git archive が時間切れ"; return null; }
            if (p.ExitCode != 0) { error = $"git archive が失敗しました（{errTask.Result.Trim().Split('\n')[0]}）"; return null; }
            tar.Position = 0;
            Directory.CreateDirectory(dest);
            System.Formats.Tar.TarFile.ExtractToDirectory(tar, dest, overwriteFiles: false);
            return Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Count();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            error = $"版を取り出せません（{e.GetType().Name}: {e.Message}）"; return null;
        }
    }

    /// <summary>コミットの日（yyyy-mm-dd）と題。読めなければ null。</summary>
    public static (string Date, string Subject)? CommitInfo(string dir, string rev)
    {
        var o = Git(dir, ["log", "-1", "--format=%cs%x09%s", rev, "--"], out _);
        if (o is null) return null;
        var t = o.Trim(); var i = t.IndexOf('\t');
        return i > 0 ? (t[..i], t[(i + 1)..]) : null;
    }

    internal static string? Git(string dir, IReadOnlyList<string> args, out string? error)
    {
        error = null;
        try
        {
            var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
            foreach (var a in new[] { "-c", "core.quotepath=false", "-C", dir }.Concat(args)) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) { error = "git を起動できません"; return null; }
            var errTask = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(60000)) { try { p.Kill(); } catch (InvalidOperationException) { } error = "時間切れ"; return null; }
            var err = errTask.Result.Trim();
            if (p.ExitCode != 0) { error = err.Split('\n')[0]; return null; }
            return o;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { error = "git がありません"; return null; }
    }
}
