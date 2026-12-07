using System.Text;

namespace SqlIsql.Desktop;

/// <summary>Reads CSV (RFC 4180 quoting, embedded newlines, BOM) and turns it into an INSERT script the user can review and run.</summary>
public static class CsvTools
{
    public const int MaxImportRows = 20_000;

    /// <summary>Picks comma, semicolon or tab from the first line (outside quotes).</summary>
    public static char DetectDelimiter(string text)
    {
        int comma = 0, semi = 0, tab = 0;
        var inQuotes = false;
        foreach (var ch in text)
        {
            if (ch == '"') inQuotes = !inQuotes;
            else if (!inQuotes && (ch == '\n' || ch == '\r')) break;
            else if (!inQuotes) { if (ch == ',') comma++; else if (ch == ';') semi++; else if (ch == '\t') tab++; }
        }

        return tab > comma && tab >= semi ? '\t' : semi > comma ? ';' : ',';
    }

    public static List<List<string>> Parse(string text, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(ch);
                continue;
            }

            if (ch == '"' && field.Length == 0) { inQuotes = true; any = true; }
            else if (ch == delimiter) { row.Add(field.ToString()); field.Clear(); any = true; }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
                row = [];
                field.Clear();
                any = false;
            }
            else { field.Append(ch); any = true; }
        }

        if (inQuotes) throw new FormatException("The file ends inside a quoted value (unbalanced quote).");
        if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    /// <summary>"dbo.My Table" or "[dbo].[My Table]" becomes "[dbo].[My Table]".</summary>
    public static string QuoteName(string name)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var bracket = false;
        var text = name.Trim();
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '[' && !bracket) bracket = true;
            else if (ch == ']' && bracket && i + 1 < text.Length && text[i + 1] == ']') { sb.Append(']'); i++; }
            else if (ch == ']' && bracket) bracket = false;
            else if (ch == '.' && !bracket) { parts.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }

        parts.Add(sb.ToString());
        if (parts.Any(p => p.Trim().Length == 0)) throw new FormatException($"'{name}' is not a valid table name.");
        return string.Join('.', parts.Select(p => "[" + p.Trim().Replace("]", "]]") + "]"));
    }

    public static string Literal(string value, bool unicode) => (unicode ? "N'" : "'") + value.Replace("'", "''") + "'";

    /// <summary>One INSERT per row. Nothing runs until the user executes the script, and it is not committed until they Commit.</summary>
    public static string BuildInsertScript(string table, List<List<string>> rows, bool firstRowIsHeader, bool emptyAsNull, bool unicodeLiterals, string sourceName)
    {
        if (rows.Count == 0) throw new FormatException("The file is empty.");
        var quotedTable = QuoteName(table);
        var width = rows[0].Count;
        var data = firstRowIsHeader ? rows.Skip(1).ToList() : rows;
        if (data.Count == 0) throw new FormatException("The file has a header row but no data rows.");
        if (data.Count > MaxImportRows) throw new FormatException($"The file has {data.Count:N0} data rows; at most {MaxImportRows:N0} can be imported at once. Split the file.");

        string? columns = null;
        if (firstRowIsHeader)
        {
            if (rows[0].Any(h => h.Trim().Length == 0)) throw new FormatException("The header row has an empty column name.");
            columns = " (" + string.Join(", ", rows[0].Select(h => "[" + h.Trim().Replace("]", "]]") + "]")) + ")";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"-- Imported from {sourceName}: {data.Count:N0} row(s) into {quotedTable}. Review, run, then Commit or Rollback.");
        for (var i = 0; i < data.Count; i++)
        {
            var r = data[i];
            if (r.Count != width)
                throw new FormatException($"Row {i + 1 + (firstRowIsHeader ? 1 : 0)} has {r.Count} value(s) but the first row has {width}.");
            sb.Append("INSERT INTO ").Append(quotedTable).Append(columns).Append(" VALUES (")
              .Append(string.Join(", ", r.Select(v => emptyAsNull && v.Length == 0 ? "NULL" : Literal(v, unicodeLiterals))))
              .AppendLine(");");
        }

        return sb.ToString();
    }
}
