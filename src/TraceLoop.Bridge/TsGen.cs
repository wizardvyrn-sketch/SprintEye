using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace TraceLoop.Bridge;

/// <summary>
/// C# の契約の型と、Bridge に登録された要求(種類・入力・出力)から TypeScript の型を生成する(R-09「型の一本化」)。
/// 手で書いた対応表を持たない: 登録を足せば `Methods` に出る。画面側は生成された型だけを見る。
/// </summary>
public static class TsGen
{
    /// <summary>登録済みの Bridge から TypeScript の型を作る。</summary>
    public static string Generate(IReadOnlyDictionary<string, Bridge.Handler> handlers)
    {
        var seen = new Dictionary<string, Type>();   // 名前 → 型(生成する interface)
        string Ts(Type t)
        {
            t = Nullable.GetUnderlyingType(t) ?? t;
            if (t == typeof(string)) return "string";
            if (t == typeof(bool)) return "boolean";
            if (t.IsPrimitive || t == typeof(decimal)) return "number";
            if (t == typeof(object) || t == typeof(JsonElement) || t == typeof(System.Text.Json.Nodes.JsonNode)) return "unknown";
            if (t.IsEnum) return string.Join(" | ", Enum.GetNames(t).Select(n => $"\"{JsonNamingPolicy.CamelCase.ConvertName(n)}\""));
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) return $"{Wrap(Ts(t.GetGenericArguments()[0]))}[]";
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)) return $"Record<string, {Ts(t.GetGenericArguments()[1])}>";
            seen.TryAdd(t.Name, t);
            return t.Name;
        }
        static string Wrap(string s) => s.Contains(' ') ? $"({s})" : s;

        var sb = new StringBuilder();
        sb.AppendLine("// 生成物(gen-ts)。C# の Contract.cs と Bridge の登録から作る。手で編集しない。");
        sb.AppendLine($"export const CONTRACT_VERSION = \"{Contract.Version}\";");
        sb.AppendLine($"export const MAX_MESSAGE_BYTES = {Contract.MaxMessageBytes};");
        sb.AppendLine($"export const PROGRESS_INTERVAL_MS = {Contract.ProgressIntervalMs};");
        sb.AppendLine();
        sb.AppendLine("export type Kind = " + string.Join(" | ", Enum.GetNames<Kind>().Select(n => $"\"{JsonNamingPolicy.CamelCase.ConvertName(n)}\"")) + ";");
        var codes = typeof(Codes).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToList();
        sb.AppendLine("export type ErrorCode = " + string.Join(" | ", codes.Select(c => $"\"{c}\"")) + ";");
        sb.AppendLine("/** 再試行して意味があるか(C# の Codes.Retryable と同じ。応答の retryable が正) */");
        sb.AppendLine("export const RETRYABLE: ReadonlySet<string> = new Set([" + string.Join(", ", codes.Where(Codes.Retryable).Select(c => $"\"{c}\"")) + "]);");
        sb.AppendLine("export const DEFAULT_DEADLINE_MS: Record<Kind, number> = { " + string.Join(", ", Enum.GetValues<Kind>().Select(k => $"{JsonNamingPolicy.CamelCase.ConvertName(k.ToString())}: {Contract.DefaultDeadlineMs(k)}")) + " };");
        sb.AppendLine("/** 実行時に要る種類の表(型だけでは実行時に分からない)。Methods と同じ登録から作る */");
        sb.AppendLine("export const KINDS: Record<string, Kind> = { " + string.Join(", ", handlers.OrderBy(kv => kv.Key).Select(kv => $"\"{kv.Key}\": \"{JsonNamingPolicy.CamelCase.ConvertName(kv.Value.Kind.ToString())}\"")) + " };");
        sb.AppendLine();

        // 登録された要求
        var methods = new StringBuilder();
        methods.AppendLine("/** 登録された要求。キー = type。kind は並行・時間切れの規則(C# の Kind) */");
        methods.AppendLine("export interface Methods {");
        foreach (var (type, h) in handlers.OrderBy(kv => kv.Key))
            methods.AppendLine($"  \"{type}\": {{ kind: \"{JsonNamingPolicy.CamelCase.ConvertName(h.Kind.ToString())}\"; in: {Ts(h.In)}; out: {Ts(h.Out)} }};");
        methods.AppendLine("}");
        // 特別な要求(hello・cancel)と進捗
        foreach (var t in new[] { typeof(HelloRequest), typeof(HelloResult), typeof(CancelRequest), typeof(CancelResult), typeof(Progress) }) Ts(t);

        // interface(再帰: 中で使われた型も出す)
        var done = new HashSet<string>(); var body = new StringBuilder();
        while (seen.Keys.Except(done).FirstOrDefault() is { } name)
        {
            done.Add(name); var t = seen[name];
            body.AppendLine($"export interface {name} {{");
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.DeclaringType == t))
            {
                var required = p.GetCustomAttribute<RequiredMemberAttribute>() is not null;
                var nullable = !p.PropertyType.IsValueType ? new NullabilityInfoContext().Create(p).WriteState == NullabilityState.Nullable : Nullable.GetUnderlyingType(p.PropertyType) is not null;
                body.AppendLine($"  {JsonNamingPolicy.CamelCase.ConvertName(p.Name)}{(required ? "" : "?")}: {Ts(p.PropertyType)}{(nullable ? " | null" : "")};");
            }
            body.AppendLine("}");
        }
        sb.Append(body).AppendLine();
        sb.AppendLine("export interface ErrorBody { code: ErrorCode; message: string; retryable: boolean; details?: unknown }");
        sb.AppendLine("export interface Response<T = unknown> { id: string | null; ok: boolean; result?: T; error?: ErrorBody }");
        sb.AppendLine("export interface ProgressMessage { type: \"progress\"; id: string; payload: Progress }");
        sb.AppendLine("export interface EventMessage { type: \"event\"; name: string; payload: unknown }");
        sb.AppendLine("export type Incoming = Response | ProgressMessage | EventMessage;");
        sb.AppendLine();
        sb.Append(methods);
        return sb.ToString();
    }
}
