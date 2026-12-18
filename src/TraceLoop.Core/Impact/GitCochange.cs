using System.Diagnostics;
using System.Text;

namespace TraceLoop.Core.Impact;

/// <summary>
/// 過去に起点のファイルと一緒に変わったファイルの重み（ファイル単位）。構成管理の履歴を読むだけ（git CLI。書き込まない・外へ送らない）。
/// 1 コミットの重みは 1 / そのコミットのファイル数。30 ファイルを超えるコミット（最初の足場など）は除く。
/// </summary>
public static class GitCochange
{
    public const int MaxFilesPerCommit = 30;

    static string? Git(string dir, string args, out bool ok)
    {
        ok = false;
        try
        {
            var psi = new ProcessStartInfo("git", $"-c core.quotepath=false -C \"{dir}\" {args}")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var errTask = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEnd();
            ok = p.WaitForExit(60000) && p.ExitCode == 0;
            _ = errTask.Result;
            return ok ? o : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException) { return null; }
    }

    /// <summary>履歴の文字列（<c>git log --name-only --format=@%H</c> の出力）から、起点のファイルとの共変更の重みを求める。</summary>
    public static Dictionary<string, double> FromLog(string log, IReadOnlyCollection<string> startFiles, string prefix, Func<string, bool> isSource)
    {
        var commits = new List<HashSet<string>>();
        HashSet<string>? cur = null;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith('@')) { cur = []; commits.Add(cur); }
            else if (line.Length > 0 && cur is not null && line.StartsWith(prefix, StringComparison.Ordinal))
            {
                var rel = line[prefix.Length..];
                if (isSource(rel)) cur.Add(rel);
            }
        }
        var starts = startFiles.ToHashSet(StringComparer.Ordinal);
        var cc = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var files in commits)
        {
            if (files.Count > MaxFilesPerCommit || !files.Overlaps(starts)) continue;
            foreach (var f in files)
                if (!starts.Contains(f)) cc[f] = cc.GetValueOrDefault(f) + 1.0 / files.Count;
        }
        return cc;
    }

    /// <summary>root のフォルダの git 履歴から求める。git が無い・履歴が読めないときは null（信号なし）。</summary>
    /// <param name="rev">この版より前の履歴だけを見る（既定は HEAD まで）。</param>
    public static Dictionary<string, double>? Compute(string rootDir, string? rev, IReadOnlyCollection<string> startFiles, Func<string, bool> isSource)
    {
        var prefix = Git(rootDir, "rev-parse --show-prefix", out var ok1);
        if (!ok1 || prefix is null) return null;
        prefix = prefix.Trim().Replace('\\', '/');
        var log = Git(rootDir, $"log --name-only --format=@%H {rev ?? "HEAD"} --", out var ok2);
        return ok2 && log is not null ? FromLog(log, startFiles, prefix, isSource) : null;
    }
}
