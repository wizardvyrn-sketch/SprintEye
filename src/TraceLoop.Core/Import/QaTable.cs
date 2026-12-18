using System.Globalization;
using System.Text;
using ExcelDataReader;

namespace TraceLoop.Core.Import;

/// <summary>Excel / CSV の 1 シート分の表（セルは文字列に直したもの。空は null）。</summary>
public sealed record QaTable(string Name, IReadOnlyList<string?[]> Rows)
{
    /// <summary>1 始まりの行・0 始まりの列のセル。範囲外は null。</summary>
    public string? Cell(int row1, int col) => row1 >= 1 && row1 <= Rows.Count && col >= 0 && col < Rows[row1 - 1].Length ? Rows[row1 - 1][col] : null;
}

public sealed class QaImportException(string message) : Exception(message);

/// <summary>
/// Excel（.xlsx）・CSV の読み取り（spec 04 §4.4。元のファイルは読むだけ。Excel で開いたままでも共有モードで読む）。
/// No の数値セルは整数の文字列に直す（<c>1</c> → <c>"1"</c>）、日付セルは <c>YYYY-MM-DD</c>、結合セルは範囲の全体に展開、数式セルは保存された値だけ、
/// CSV の文字コードは自動判定（BOM つき・正しい UTF-8 なら UTF-8、それ以外は Shift_JIS）。
/// </summary>
public static class QaTableReader
{
    static QaTableReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static bool IsCsv(string path) => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    /// <param name="encoding">CSV の文字コード: null・"auto"（自動判定）・"utf-8"・"shift_jis"。</param>
    public static IReadOnlyList<QaTable> Read(string path, string? encoding = null)
    {
        if (!File.Exists(path)) throw new QaImportException($"ファイルがありません: {Path.GetFileName(path)}");
        byte[] bytes;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            bytes = ms.ToArray();
        }
        catch (IOException e) { throw new QaImportException($"ファイルを読めません（{e.GetType().Name}）: {Path.GetFileName(path)}"); }

        var csv = IsCsv(path);
        if (csv) bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Decode(bytes, encoding))).ToArray();
        try
        {
            using var stream = new MemoryStream(bytes);
            using var reader = csv ? ExcelReaderFactory.CreateCsvReader(stream) : ExcelReaderFactory.CreateReader(stream);
            var tables = new List<QaTable>();
            do
            {
                var rows = new List<string?[]>();
                while (reader.Read())
                {
                    var row = new string?[reader.FieldCount];
                    for (var i = 0; i < row.Length; i++) row[i] = Text(reader.GetValue(i));
                    rows.Add(row);
                }
                foreach (var m in reader.MergeCells ?? [])
                {
                    // 結合セルの値は先頭のセルにしか入らない。範囲の全体に展開する
                    if (m.FromRow >= rows.Count || m.FromColumn >= rows[m.FromRow].Length) continue;
                    var v = rows[m.FromRow][m.FromColumn];
                    for (var r = m.FromRow; r <= m.ToRow && r < rows.Count; r++)
                        for (var cc = m.FromColumn; cc <= m.ToColumn && cc < rows[r].Length; cc++)
                            rows[r][cc] ??= v;
                }
                tables.Add(new QaTable(csv ? Path.GetFileNameWithoutExtension(path) : reader.Name, rows));
            } while (reader.NextResult());
            return tables;
        }
        catch (Exception e) when (e is InvalidDataException or ExcelDataReader.Exceptions.HeaderException or ExcelDataReader.Exceptions.ExcelReaderException or NotSupportedException)
        {
            throw new QaImportException($"表として読めません（{e.GetType().Name}）: {Path.GetFileName(path)}");
        }
    }

    static string Decode(byte[] bytes, string? encoding)
    {
        var e = (encoding ?? "auto").ToLowerInvariant();
        if (e is "utf-8" or "utf8") return new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');
        if (e is "shift_jis" or "shift-jis" or "sjis" or "cp932") return Encoding.GetEncoding(932).GetString(bytes);
        if (e != "auto") throw new QaImportException($"文字コードの指定が正しくありません: {encoding}（auto / utf-8 / shift_jis）");
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(932).GetString(bytes); }
    }

    static string? Text(object? v) => v switch
    {
        null => null,
        string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
        double d => d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        var o => Convert.ToString(o, CultureInfo.InvariantCulture),
    };
}
