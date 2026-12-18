using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindowSpike;

/// <summary>
/// ログ 1 行の組み立て(spec 08 §8.1)。**項目はイベントごとの閉じた一覧**で、一覧にないキーは書けない(例外)。
/// 値は数・真偽・短い識別子だけ(自由な文字列の口を持たない)。試作は bridge・internal_error の 2 イベントだけ。
/// 製品ではイベントごとの record にして、型で書けないものを決める。
/// </summary>
public static class LogLine
{
    public static readonly IReadOnlyDictionary<string, string[]> Allowed = new Dictionary<string, string[]>
    {
        ["bridge"] = ["kind", "type", "outcome", "code", "ms"],
        ["internal_error"] = ["ref", "exception", "type"],
    };
    private static readonly string[] Common = ["t", "ev", "lvl", "src", "run", "req"];
    public static string Src = "app";
    public static readonly string Run = Guid.NewGuid().ToString("N")[..8];

    public static string Make(string ev, string lvl, string? req, params (string Key, object? Value)[] fields)
    {
        if (!Allowed.TryGetValue(ev, out var keys)) throw new InvalidOperationException("unknown log event: " + ev);
        var o = new JsonObject { ["t"] = DateTimeOffset.Now.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz"), ["ev"] = ev, ["lvl"] = lvl, ["src"] = Src, ["run"] = Run };
        if (req is not null) o["req"] = req;
        foreach (var (k, v) in fields)
        {
            if (!keys.Contains(k)) throw new InvalidOperationException($"log key not allowed for {ev}: {k}");
            if (v is not null) o[k] = JsonValue.Create(v);
        }
        return o.ToJsonString();
    }

    public static bool IsCommon(string key) => Common.Contains(key);
}
