using System.Text;
using ClosedXML.Excel;
using ExcelDataReader;

namespace StackSpike;

/// <summary>Excel / CSV の読み取りライブラリ比較（ClosedXML と ExcelDataReader）。架空の Q&A 表を作って読む。</summary>
public static class ExcelSpike
{
    public static int Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var xlsx = Path.Combine(outDir, "qa-spike.xlsx");
        var csv = Path.Combine(outDir, "qa-spike-sjis.csv");
        Make(xlsx, csv);

        Console.WriteLine("== ExcelDataReader (xlsx) ==");
        using (var fs = File.Open(xlsx, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var r = ExcelReaderFactory.CreateReader(fs))
        {
            do
            {
                Console.WriteLine($"sheet '{r.Name}' rows={r.RowCount} merged={string.Join(",", (r.MergeCells ?? []).Select(m => $"R{m.FromRow + 1}C{m.FromColumn + 1}:R{m.ToRow + 1}C{m.ToColumn + 1}"))}");
                int row = 0;
                while (r.Read())
                {
                    row++;
                    if (row is >= 3 and <= 8)
                        Console.WriteLine($"  r{row}: " + string.Join(" | ", Enumerable.Range(0, r.FieldCount).Select(i => r.GetValue(i) is { } v ? $"{v.GetType().Name}:{v}" : "null")));
                }
            } while (r.NextResult());
        }

        Console.WriteLine("== ClosedXML (xlsx) ==");
        using (var fs = File.Open(xlsx, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var wb = new XLWorkbook(fs))
        {
            foreach (var ws in wb.Worksheets)
            {
                Console.WriteLine($"sheet '{ws.Name}' used={ws.RangeUsed()?.RangeAddress} merged={string.Join(",", ws.MergedRanges.Select(m => m.RangeAddress.ToString()))}");
                if (ws.Name != "Q&A") continue;
                foreach (var rr in new[] { 4, 5, 6, 7 })
                    Console.WriteLine($"  r{rr}: " + string.Join(" | ", Enumerable.Range(1, 8).Select(c => { var cell = ws.Cell(rr, c); return $"{cell.DataType}:{cell.Value}"; })));
                var merged = ws.Cell(6, 4).MergedRange();
                Console.WriteLine($"  merged cell D7 value (via D6 range) = '{ws.Cell(7, 4).Value}', range = {merged?.RangeAddress}");
            }
        }

        Console.WriteLine("== ロック中のファイル（Excel で開いたまま、を模擬）==");
        using (var holder = new FileStream(xlsx, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Try("File.OpenRead（既定の共有）", () => { using var s = File.OpenRead(xlsx); });
            Try("FileShare.ReadWrite で開く", () => { using var s = File.Open(xlsx, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var r = ExcelReaderFactory.CreateReader(s); r.Read(); });
            Try("ClosedXML new XLWorkbook(path)", () => { using var wb = new XLWorkbook(xlsx); });
        }

        Console.WriteLine("== CSV (Shift_JIS) ==");
        foreach (var (label, cfg) in new[]
        {
            ("FallbackEncoding 既定", new ExcelReaderConfiguration()),
            ("FallbackEncoding=932", new ExcelReaderConfiguration { FallbackEncoding = Encoding.GetEncoding(932) }),
            ("AutodetectSeparators 既定 + 932", new ExcelReaderConfiguration { FallbackEncoding = Encoding.GetEncoding(932), AutodetectSeparators = [',', '\t', ';'] }),
        })
        {
            using var fs = File.OpenRead(csv);
            using var r = ExcelReaderFactory.CreateCsvReader(fs, cfg);
            r.Read(); r.Read();
            Console.WriteLine($"  {label}: row2 col3 = '{r.GetValue(2)}'");
        }

        Console.WriteLine("== DLL サイズ（出力フォルダ）==");
        long total = 0, cx = 0, edr = 0;
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
        {
            var name = Path.GetFileName(f); var len = new FileInfo(f).Length; total += len;
            if (name.StartsWith("ClosedXML") || name.StartsWith("DocumentFormat") || name.StartsWith("SixLabors") || name.StartsWith("ExcelNumberFormat") || name.StartsWith("RBush") || name.StartsWith("XLParser") || name.StartsWith("Irony") || name.StartsWith("System.IO.Packaging") || name.StartsWith("Microsoft.IO.RecyclableMemoryStream")) cx += len;
            if (name.StartsWith("ExcelDataReader")) edr += len;
        }
        Console.WriteLine($"  ClosedXML 系 {cx / 1024} KB / ExcelDataReader {edr / 1024} KB / 出力全体 {total / 1024} KB");
        return 0;
    }

    /// <summary>xlsx の中身を ExcelDataReader で読んで、シートごとの寸法・結合・セルの型を表示する（取り込みの確認用）。</summary>
    public static int Dump(string path)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var fs = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = ExcelReaderFactory.CreateReader(fs);
        do
        {
            Console.WriteLine($"== シート '{r.Name}'  行 {r.RowCount} × 列 {r.FieldCount}  結合: {string.Join(", ", (r.MergeCells ?? []).Select(m => $"R{m.FromRow + 1}C{m.FromColumn + 1}:R{m.ToRow + 1}C{m.ToColumn + 1}"))}");
            var row = 0;
            while (r.Read())
            {
                row++;
                var cells = Enumerable.Range(0, r.FieldCount).Select(i => r.GetValue(i) switch
                {
                    null => "·",
                    DateTime dt => $"D:{dt:yyyy-MM-dd}",
                    double dbl => $"N:{dbl}",
                    string s => "S:" + (s.Length > 18 ? s[..18].Replace("\n", "⏎") + "…" : s.Replace("\n", "⏎")),
                    var o => o.GetType().Name + ":" + o,
                });
                Console.WriteLine($"  r{row,-3} {string.Join(" | ", cells)}");
            }
        } while (r.NextResult());
        return 0;
    }

    static void Try(string label, Action a)
    {
        try { a(); Console.WriteLine($"  {label}: OK"); }
        catch (Exception e) { Console.WriteLine($"  {label}: {e.GetType().Name}"); }
    }

    static void Make(string xlsx, string csv)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("Q&A");
        ws.Cell(1, 1).Value = "FocusCoach Q&A（架空）";
        string[] head = ["No", "日付", "質問者", "質問", "回答者", "回答", "状態", "関連ID"];
        for (var i = 0; i < head.Length; i++) ws.Cell(3, i + 1).Value = head[i];
        // r4: No が数値セル、日付が日付セル
        ws.Cell(4, 1).Value = 1; ws.Cell(4, 2).Value = new DateTime(2026, 11, 5); ws.Cell(4, 3).Value = "利用者代表";
        ws.Cell(4, 4).Value = "中断理由をどこに見せるか"; ws.Cell(4, 5).Value = "プロダクト責任者"; ws.Cell(4, 6).Value = "A/B のメリット・デメリットを回答済み";
        ws.Cell(4, 7).Value = "案提示・決定待ち"; ws.Cell(4, 8).Value = "F2611_001";
        // r5: 枝番の行（No が文字列）
        ws.Cell(5, 1).Value = "1-1"; ws.Cell(5, 2).Value = new DateTime(2026, 11, 6); ws.Cell(5, 4).Value = "入力を必須にするか"; ws.Cell(5, 7).Value = "未回答";
        // r6-7: 質問セルを結合、案を枝番で
        ws.Cell(6, 1).Value = "2-A"; ws.Cell(7, 1).Value = "2-B";
        ws.Range(6, 4, 7, 4).Merge(); ws.Cell(6, 4).Value = "再開カードの文言";
        ws.Cell(6, 6).Value = "案A: 短く"; ws.Cell(7, 6).Value = "案B: 詳しく";
        // 数式
        ws.Cell(8, 1).Value = 3; ws.Cell(8, 7).FormulaA1 = "IF(F8=\"\",\"未回答\",\"回答済み\")";
        // 別シート（案）
        var alt = wb.AddWorksheet("案");
        alt.Cell(1, 1).Value = "No"; alt.Cell(1, 2).Value = "案"; alt.Cell(1, 3).Value = "メリット"; alt.Cell(1, 4).Value = "デメリット";
        alt.Cell(2, 1).Value = "1"; alt.Cell(2, 2).Value = "A"; alt.Cell(2, 3).Value = "見落とさない"; alt.Cell(2, 4).Value = "長くなる";
        wb.SaveAs(xlsx);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        File.WriteAllText(csv, "No,日付,質問者,質問\r\n1,2026/11/05,利用者代表,中断理由をどこに見せるか\r\n", Encoding.GetEncoding(932));
    }
}
