using System.Reflection;

namespace TraceLoop.Core.Import;

/// <summary>指示のひな形に差し込む値。未指定の項目は、利用者が気づけるよう <c>&lt;…&gt;</c> の形で残す。</summary>
public sealed record PromptValues
{
    public string? Project { get; init; }
    public string? Root { get; init; }
    public string? SourcePath { get; init; }
    public IReadOnlyList<string> ManualFiles { get; init; } = [];
    public string? OutFile { get; init; }
    public string? FixedFile { get; init; }
    public IReadOnlyList<string> Viewpoints { get; init; } = [];
}

/// <summary>
/// 別の Claude（業務のアカウントの Claude Code など）に渡す指示のひな形（docs/templates/）。<c>generate</c> は取り込みファイルの作成、<c>check</c> は点検。
/// ひな形の本文は docs/templates/ が正本で、ビルドで Core に埋め込む。<c>{{...}}</c> を値で置き換えて出す。
/// </summary>
public static class PromptTemplates
{
    public static readonly IReadOnlyList<string> Kinds = ["generate", "check"];

    /// <summary>作成の指示で、利用者が足さなくても入れる観点。</summary>
    public static readonly IReadOnlyList<string> DefaultGenerateViewpoints =
    [
        "手作業の資料の言葉（機能名・用語）をそのまま使い、勝手に言い換えない",
        "影響個所は「このタスクで直す・確かめるファイル」。呼び出し元・呼び出し先・同じデータを読み書きする処理・画面（XAML）・設定・DB・文書・テストも探す",
        "既存のテストがある機能は、そのテストファイルを「影響確認」のアイテムとして挙げる。テストがない影響個所は「追加テスト」のアイテムにする",
        "1 つのタスクの影響個所が多いときは、変更の中心（変更箇所）と、確かめるだけの場所（影響確認）を分ける",
    ];

    public static string Template(string name)
    {
        var asm = typeof(PromptTemplates).Assembly;
        using var s = asm.GetManifestResourceStream($"templates/{name}.md") ?? throw new InvalidOperationException($"ひな形がありません: {name}");
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        return r.ReadToEnd().Replace("\r\n", "\n");
    }

    /// <summary>取り込みファイルの形式の説明（作成・点検の指示に差し込まれる）。</summary>
    public static string Format() => Template("import-format");

    public static string Render(string kind, PromptValues v)
    {
        if (!Kinds.Contains(kind)) throw new ArgumentException($"指示の種類は {string.Join(" / ", Kinds)} のどれかです（{kind}）");
        var text = Template(kind == "generate" ? "import-generate" : "import-check");
        string Or(string? s, string placeholder) => string.IsNullOrWhiteSpace(s) ? placeholder : s;
        var outFile = Or(v.OutFile, "traceloop-import.yml");
        var viewpoints = kind == "generate"
            ? string.Join("\n", DefaultGenerateViewpoints.Concat(v.Viewpoints).Select(x => $"- {x}"))
            : string.Join("\n", v.Viewpoints.Select((x, i) => $"| 追加 {i + 1} | {x} | 全件 |"));
        var map = new Dictionary<string, string>
        {
            ["project"] = Or(v.Project, "<プロジェクト名>"),
            ["root"] = Or(v.Root, "<root 名>"),
            ["sourcePath"] = Or(v.SourcePath, "<ソースのフォルダ>"),
            ["manualFiles"] = v.ManualFiles.Count == 0 ? "（なし。あれば渡してください）" : string.Join("、", v.ManualFiles.Select(f => $"`{f}`")),
            ["outFile"] = outFile,
            ["fixedFile"] = Or(v.FixedFile, Path.ChangeExtension(outFile, null) + ".fixed.yml"),
            ["viewpoints"] = viewpoints,
        };
        foreach (var (k, val) in map) text = text.Replace("{{" + k + "}}", val);
        return text.Replace("{{format}}", Format().TrimEnd('\n'));
    }
}
