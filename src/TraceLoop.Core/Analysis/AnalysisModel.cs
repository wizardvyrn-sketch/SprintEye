using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TraceLoop.Core.Analysis;

// 解析部品（言語ごとに 1 つ）が返す形 analysis/1（spec 02 §2.5、docs/spec/schema/analysis.schema.json）。
// 台帳・検査・洗い出しはこの形にだけ依存する（C# 以外の解析部品を足しても変えない）。値は台帳の語（kind の日本語・certainty・level）と英語の識別子。

public sealed record AnalysisAnalyzer(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("engine")] string? Engine,
    [property: JsonPropertyName("fingerprint")] string? Fingerprint);

public sealed record AnalysisSource(
    [property: JsonPropertyName("root")] string Root,
    [property: JsonPropertyName("vcs")] string Vcs,
    [property: JsonPropertyName("rev"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Rev,
    [property: JsonPropertyName("tree")] string Tree,
    [property: JsonPropertyName("dirty")] bool? Dirty = null);

public sealed record ProjectDiag(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("tfm")] string? Tfm,
    [property: JsonPropertyName("source_files")] int SourceFiles,
    [property: JsonPropertyName("generated")] string Generated,
    [property: JsonPropertyName("calls")] int Calls,
    [property: JsonPropertyName("resolved")] int Resolved,
    [property: JsonPropertyName("candidate_only")] int CandidateOnly,
    [property: JsonPropertyName("unresolved")] int Unresolved,
    [property: JsonPropertyName("errors")] IReadOnlyDictionary<string, int> Errors,
    [property: JsonPropertyName("notes")] IReadOnlyList<string> Notes);

public sealed record AnalysisInput(
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("calls")] int Calls,
    [property: JsonPropertyName("unresolved_calls")] int UnresolvedCalls,
    [property: JsonPropertyName("projects")] IReadOnlyList<ProjectDiag> Projects);

public sealed record AnalysisSymbol(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("project")] string? Project,
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("container"), JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Container,
    [property: JsonPropertyName("hash")] string Hash,
    [property: JsonPropertyName("tokens")] int? Tokens,
    [property: JsonPropertyName("fp")] string? Fp,
    [property: JsonPropertyName("lines")] int[]? Lines,
    [property: JsonPropertyName("synthetic")] bool? Synthetic = null,
    [property: JsonPropertyName("generated")] bool? Generated = null,
    [property: JsonPropertyName("terms")] string? Terms = null,
    [property: JsonPropertyName("comment")] string? Comment = null,
    [property: JsonPropertyName("types")] IReadOnlyList<string>? Types = null,
    [property: JsonPropertyName("wire")] bool? Wire = null);

public sealed record AnalysisEntry(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("certainty")] string Certainty,
    [property: JsonPropertyName("evidence")] string? Evidence);

public sealed record AnalysisCall(
    [property: JsonPropertyName("from")] string From,
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("certainty")] string Certainty,
    [property: JsonPropertyName("via")] string Via,
    [property: JsonPropertyName("count")] int Count);

public sealed record AnalysisData(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("access")] string Access,
    [property: JsonPropertyName("certainty")] string Certainty,
    [property: JsonPropertyName("count")] int Count);

public sealed record AnalysisBranch(
    [property: JsonPropertyName("symbol")] string Symbol,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("locator")] string Locator);

/// <summary>解析の結果。<see cref="Schema"/> は常に <c>analysis/1</c>。</summary>
public sealed record AnalysisResult(
    [property: JsonPropertyName("analyzer")] AnalysisAnalyzer Analyzer,
    [property: JsonPropertyName("source")] AnalysisSource Source,
    [property: JsonPropertyName("input")] AnalysisInput Input,
    [property: JsonPropertyName("symbols")] IReadOnlyList<AnalysisSymbol> Symbols,
    [property: JsonPropertyName("entries")] IReadOnlyList<AnalysisEntry> Entries,
    [property: JsonPropertyName("calls")] IReadOnlyList<AnalysisCall> Calls,
    [property: JsonPropertyName("data")] IReadOnlyList<AnalysisData> Data,
    [property: JsonPropertyName("branches")] IReadOnlyList<AnalysisBranch> Branches)
{
    [JsonPropertyName("schema")] public string Schema => "analysis/1";

    public const string Good = "良好", Degraded = "低下", Poor = "不良";
    /// <summary>0.90A: 解析した記号が 1 つも無いときの表示（<see cref="AnalysisInput.Level"/> には入れない）。</summary>
    public const string NoTarget = "対象なし";

    /// <summary>入力の品質。未解決の呼び出しの割合で決める [仮案-26]: 1% 未満＝良好、5% 未満＝低下、それ以上＝不良。</summary>
    public static string LevelOf(int calls, int unresolved)
    {
        var ratio = calls == 0 ? 0 : (double)unresolved / calls;
        return ratio < 0.01 ? Good : ratio < 0.05 ? Degraded : Poor;
    }

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>analysis/1 の JSON（出力には関数名が入る。台帳・ログには入れない）。</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Options);

    public static AnalysisResult FromJson(string json) => JsonSerializer.Deserialize<AnalysisResult>(json, Options) ?? throw new JsonException("空の解析結果です");
}
