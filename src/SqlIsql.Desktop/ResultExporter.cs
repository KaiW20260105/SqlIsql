using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using SqlIsql.Execution;

namespace SqlIsql.Desktop;

/// <summary>Writes a result set to a CSV or Excel (.xlsx) file. Values are written as fetched (the row limit applies); NULL becomes an empty cell.</summary>
public static class ResultExporter
{
    public const int MaxXlsxRows = 1_048_575;

    public static void WriteCsv(string path, ResultSetData rs)
    {
        // UTF-8 with a byte-order mark so Excel reads accented characters correctly.
        using var w = new StreamWriter(path, false, new UTF8Encoding(true));
        w.Write(string.Join(',', rs.Columns.Select(c => CsvField(c.Name))));
        w.Write("\r\n");
        for (var r = 0; r < rs.Rows.RowCount; r++)
        {
            for (var c = 0; c < rs.Columns.Count; c++)
            {
                if (c > 0) w.Write(',');
                w.Write(CsvField(Text(rs.Rows.GetValue(r, c))));
            }

            w.Write("\r\n");
        }
    }

    public static void WriteXlsx(string path, ResultSetData rs)
    {
        if (rs.Rows.RowCount > MaxXlsxRows)
            throw new InvalidOperationException($"Excel supports at most {MaxXlsxRows:N0} data rows; this result has {rs.Rows.RowCount:N0}. Export to CSV instead or lower the row limit.");
        if (rs.Columns.Count > 16384) throw new InvalidOperationException("Excel supports at most 16,384 columns.");

        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Add(zip, "[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
        Add(zip, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add(zip, "xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Results\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        Add(zip, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");

        using var w = new StreamWriter(zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        w.Write("<row r=\"1\">");
        for (var c = 0; c < rs.Columns.Count; c++) w.Write(StringCell(c, 1, rs.Columns[c].Name));
        w.Write("</row>");
        for (var r = 0; r < rs.Rows.RowCount; r++)
        {
            w.Write($"<row r=\"{r + 2}\">");
            for (var c = 0; c < rs.Columns.Count; c++) w.Write(Cell(c, r + 2, rs.Rows.GetValue(r, c)));
            w.Write("</row>");
        }

        w.Write("</sheetData></worksheet>");
    }

    private static void Add(ZipArchive zip, string name, string body)
    {
        using var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false));
        w.Write(body);
    }

    internal static string Text(object? v) => v switch
    {
        null or DBNull => "",
        byte[] b => "0x" + Convert.ToHexString(b),
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss.fffzzz", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };

    internal static string CsvField(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) >= 0 || s.StartsWith(' ') || s.EndsWith(' ') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    internal static string ColumnLetters(int index)
    {
        var s = "";
        for (var n = index + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
        return s;
    }

    private static string Cell(int col, int row, object? v)
    {
        if (v is null or DBNull) return "";
        var reference = ColumnLetters(col) + row;
        return v switch
        {
            sbyte or byte or short or ushort or int or uint or long or ulong => $"<c r=\"{reference}\"><v>{Text(v)}</v></c>",
            float or double or decimal when IsFinite(v) => $"<c r=\"{reference}\"><v>{Text(v)}</v></c>",
            bool b => $"<c r=\"{reference}\" t=\"b\"><v>{(b ? 1 : 0)}</v></c>",
            _ => StringCell(col, row, Text(v))
        };
    }

    private static bool IsFinite(object v) => v switch { float f => float.IsFinite(f), double d => double.IsFinite(d), _ => true };

    private static string StringCell(int col, int row, string text) =>
        $"<c r=\"{ColumnLetters(col)}{row}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(text)}</t></is></c>";

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == '&') sb.Append("&amp;");
            else if (ch == '<') sb.Append("&lt;");
            else if (ch == '>') sb.Append("&gt;");
            else if (ch is '\t' or '\n' or '\r' || (ch >= 0x20 && ch != 0xFFFE && ch != 0xFFFF)) sb.Append(ch);
        }

        return sb.ToString();
    }
}
