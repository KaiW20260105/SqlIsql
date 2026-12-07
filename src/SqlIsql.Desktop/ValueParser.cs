using System.Globalization;
using SqlIsql.Execution;

namespace SqlIsql.Desktop;

/// <summary>Converts text typed into a grid cell to the CLR value for a column's SQL type.</summary>
public static class ValueParser
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static bool IsTextType(ColumnMetadata col) => BaseType(col) is "char" or "varchar" or "nchar" or "nvarchar" or "text" or "ntext" or "xml";

    /// <summary>Throws <see cref="FormatException"/> (or <see cref="NotSupportedException"/>) when the text is not valid for the column.</summary>
    public static object? Parse(ColumnMetadata col, string text)
    {
        var type = BaseType(col);
        if (IsTextType(col))
            return text;

        var t = text.Trim();
        if (t.Length == 0 || t.Equals("NULL", StringComparison.OrdinalIgnoreCase) || t == QueryTab.NullText)
        {
            if (!col.IsNullable) throw new FormatException($"Column '{col.Name}' does not allow NULL.");
            return null;
        }

        try
        {
            return type switch
            {
                "bit" => t.ToLowerInvariant() switch
                {
                    "1" or "true" => true,
                    "0" or "false" => false,
                    _ => throw new FormatException("Enter 1/0 or true/false.")
                },
                "tinyint" => byte.Parse(t, NumberStyles.Integer, Inv),
                "smallint" => short.Parse(t, NumberStyles.Integer, Inv),
                "int" => int.Parse(t, NumberStyles.Integer, Inv),
                "bigint" => long.Parse(t, NumberStyles.Integer, Inv),
                "decimal" or "numeric" or "money" or "smallmoney" => decimal.Parse(t, NumberStyles.Number, Inv),
                "float" => double.Parse(t, NumberStyles.Float, Inv),
                "real" => float.Parse(t, NumberStyles.Float, Inv),
                "date" or "datetime" or "datetime2" or "smalldatetime" => DateTime.Parse(t, Inv, DateTimeStyles.None),
                "time" => TimeSpan.Parse(t, Inv),
                "datetimeoffset" => DateTimeOffset.Parse(t, Inv),
                "uniqueidentifier" => Guid.Parse(t),
                "binary" or "varbinary" => ParseHex(t),
                _ => throw new NotSupportedException($"Column type '{col.SqlTypeName}' cannot be edited here.")
            };
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentException)
        {
            throw new FormatException($"'{t}' is not a valid {col.SqlTypeName} value.", ex);
        }
    }

    private static byte[] ParseHex(string t)
    {
        var s = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? t[2..] : t;
        if (s.Length % 2 != 0) throw new FormatException("Enter hexadecimal bytes such as 0x1A2B.");
        return Convert.FromHexString(s);
    }

    private static string BaseType(ColumnMetadata col)
    {
        var n = col.SqlTypeName.Trim().ToLowerInvariant();
        var i = n.IndexOf('(');
        return i > 0 ? n[..i].Trim() : n;
    }
}
