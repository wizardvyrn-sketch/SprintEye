using System.Text.RegularExpressions;

namespace TraceLoop.Core.Ledger;

/// <summary>ID の書式（spec 03 §3.1）。接頭辞 1 文字 + 登録年月 YYMM + "_" + 3 桁以上の通番（共有モードの仮 ID は "t" + 英数字）。</summary>
public static class Ids
{
    const string Body = @"\d{4}_(\d{3,}|t[0-9a-z]{3,})";
    public static readonly Regex F = new($"^F{Body}$", RegexOptions.Compiled);
    public static readonly Regex T = new($"^T{Body}$", RegexOptions.Compiled);
    public static readonly Regex C = new($"^C{Body}$", RegexOptions.Compiled);
    public static readonly Regex Q = new($"^Q{Body}$", RegexOptions.Compiled);
    public static readonly Regex Item = new($@"^C{Body}-\d{{2,}}$", RegexOptions.Compiled);
    public static readonly Regex Alt = new($@"^Q{Body}-[A-Z]{{1,2}}$", RegexOptions.Compiled);
    public static readonly Regex Any = new($@"^[A-Z]{Body}(-(\d{{2,}}|[A-Z]{{1,2}}))?$", RegexOptions.Compiled);

    public static readonly Regex Date = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled);
    public static readonly Regex Timestamp = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}([+-]\d{2}:\d{2}|Z)$", RegexOptions.Compiled);
    public static readonly Regex Hash = new(@"^v\d+:[0-9a-f]{12,64}$", RegexOptions.Compiled);

    static readonly Regex Parts = new(@"^(?<p>[A-Z])(?<ym>\d{4})_(?<n>\d{3,})(-.+)?$", RegexOptions.Compiled);

    /// <summary>正式な ID（仮 ID でない）を接頭辞・年月・通番に分ける。</summary>
    public static bool TryParse(string id, out char prefix, out string yymm, out long number)
    {
        var m = Parts.Match(id);
        prefix = '\0'; yymm = ""; number = 0;
        if (!m.Success) return false;
        prefix = m.Groups["p"].Value[0];
        yymm = m.Groups["ym"].Value;
        return long.TryParse(m.Groups["n"].Value, out number);
    }

    /// <summary>開発アイテム ID（C2611_004-01）の親 C の ID。</summary>
    public static string ParentOfItem(string itemId) => itemId[..itemId.LastIndexOf('-')];

    /// <summary>案の ID（Q2611_031-A）の親 Q の ID。</summary>
    public static string ParentOfAlt(string altId) => altId[..altId.LastIndexOf('-')];
}
