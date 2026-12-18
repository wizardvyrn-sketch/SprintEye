using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Import;

/// <summary>Q&amp;A 表の 1 シートの読み方。列は見出しの文字で指す。</summary>
/// <param name="AltStyle">案の書き方: <c>branch-rows</c>（枝番の行 <c>1-A</c>）・<c>columns</c>（同じ行の複数列）・<c>none</c>。別シートの案は <see cref="QaProfile.AltSheet"/>。</param>
public sealed record QaSheetDef(string Name, int HeaderRow, IReadOnlyDictionary<string, string> Columns, string AltStyle, IReadOnlyDictionary<string, string> AltColumns);

/// <summary>別シートの案（「対象シート」+ No で質問に結び付ける）。</summary>
public sealed record QaAltSheetDef(string Name, IReadOnlyDictionary<string, string> Columns);

/// <summary>
/// Q&amp;A 取り込みの設定（spec 04 §4.4。列の対応・案の書き方・状態の対応表・文字コード。固定しない [仮案-43]）。台帳の <c>profiles/&lt;名前&gt;.yml</c> に置く。
/// </summary>
public sealed record QaProfile(string Name, string? Encoding, IReadOnlyList<QaSheetDef> Sheets, QaAltSheetDef? AltSheet, IReadOnlyDictionary<string, string> StatusMap)
{
    public static readonly string[] SheetColumnKeys = ["no", "asked_at", "asked_by", "question", "answered_by", "answered_at", "answer", "status", "refs"];
    public static readonly string[] AltColumnKeys = ["sheet", "no", "id", "summary", "pros", "cons", "proposed_by", "proposed_at", "outcome"];

    public static QaProfile Parse(string name, string yaml)
    {
        YNode root;
        try { root = YamlCodec.Parse(yaml); }
        catch (Exception e) when (e is not OutOfMemoryException) { throw new QaImportException($"取り込み設定 {name} の YAML を読めません: {e.Message}"); }
        if (root is not YMap m) throw new QaImportException($"取り込み設定 {name} は項目の一覧（マップ）で書いてください");

        string? Str(YMap map, string key) => map.Get(key) is YScalar { Kind: YKind.Str } s ? s.Text : null;
        Dictionary<string, string> Strs(YNode? n, string where, string[] allowed)
        {
            var res = new Dictionary<string, string>();
            if (n is null) return res;
            if (n is not YMap mm) throw new QaImportException($"取り込み設定 {name}: {where} はマップで書いてください");
            foreach (var e in mm.Entries)
            {
                if (allowed.Length > 0 && !allowed.Contains(e.Key)) throw new QaImportException($"取り込み設定 {name}: {where} に未知のキー '{e.Key}' があります（使える値: {string.Join("・", allowed)}）");
                if (e.Value is not YScalar { Kind: YKind.Str } v) throw new QaImportException($"取り込み設定 {name}: {where}.{e.Key} は文字列で書いてください");
                res[e.Key] = v.Text!;
            }
            return res;
        }

        var sheets = new List<QaSheetDef>();
        if (m.Get("sheets") is not YSeq ss || ss.Items.Count == 0) throw new QaImportException($"取り込み設定 {name}: sheets（読むシートの一覧）が必要です");
        foreach (var (item, i) in ss.Items.Select((x, i) => (x, i)))
        {
            if (item is not YMap sm) throw new QaImportException($"取り込み設定 {name}: sheets[{i}] はマップで書いてください");
            var sname = Str(sm, "name") ?? throw new QaImportException($"取り込み設定 {name}: sheets[{i}].name が必要です");
            var header = sm.Get("header_row") is YScalar { Kind: YKind.Int } h && h.Int >= 1 ? (int)h.Int : 1;
            var cols = Strs(sm.Get("columns"), $"sheets[{i}].columns", SheetColumnKeys);
            foreach (var req in new[] { "no", "question" })
                if (!cols.ContainsKey(req)) throw new QaImportException($"取り込み設定 {name}: sheets[{i}].columns に {req}（見出しの文字）が必要です");
            var style = "none"; var altCols = new Dictionary<string, string>();
            if (sm.Get("alternatives") is YMap am)
            {
                style = Str(am, "style") ?? "none";
                if (style is not ("branch-rows" or "columns" or "none")) throw new QaImportException($"取り込み設定 {name}: sheets[{i}].alternatives.style は branch-rows / columns / none のどれかです（{style}）");
                altCols = Strs(am.Get("columns"), $"sheets[{i}].alternatives.columns", []);
                if (style == "columns" && altCols.Count == 0) throw new QaImportException($"取り込み設定 {name}: style: columns には columns（案の記号 → 見出しの文字）が必要です");
            }
            sheets.Add(new QaSheetDef(sname, header, cols, style, altCols));
        }

        QaAltSheetDef? alt = null;
        if (m.Get("alternatives_sheet") is YMap asm)
        {
            var an = Str(asm, "name") ?? throw new QaImportException($"取り込み設定 {name}: alternatives_sheet.name が必要です");
            var cols = Strs(asm.Get("columns"), "alternatives_sheet.columns", AltColumnKeys);
            foreach (var req in new[] { "sheet", "no", "id" })
                if (!cols.ContainsKey(req)) throw new QaImportException($"取り込み設定 {name}: alternatives_sheet.columns に {req} が必要です");
            alt = new QaAltSheetDef(an, cols);
        }
        return new QaProfile(name, Str(m, "encoding"), sheets, alt, Strs(m.Get("status_map"), "status_map", []));
    }
}
