using System.Security.Principal;
using System.Text.RegularExpressions;

namespace SqlIsql.Desktop;

/// <summary>Only members of the CA\PTS-DevSup Windows group may change data; everyone else is read-only. Fails closed.</summary>
public static partial class AccessControl
{
    public const string WriteGroup = @"CA\PTS-DevSup";

    public static bool CanWrite { get; } = CheckMembership();

    private static bool CheckMembership()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WriteGroup);
        }
        catch (Exception)
        {
            return false;
        }
    }

    [GeneratedRegex(@"(?:^|[;\s)])(INSERT|UPDATE|DELETE|MERGE|TRUNCATE|LOAD\s+TABLE)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WritePattern();

    /// <summary>True when the script contains a statement that changes data (comments and string literals are ignored).</summary>
    public static bool ChangesData(string sql)
    {
        var sb = new System.Text.StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c == '\'')
            {
                for (i++; i < sql.Length; i++)
                    if (sql[i] == '\'') { if (i + 1 < sql.Length && sql[i + 1] == '\'') i++; else break; }
                sb.Append(' ');
            }
            else if (c == '-' && i + 1 < sql.Length && sql[i + 1] == '-')
            {
                while (i < sql.Length && sql[i] != '\n') i++;
                sb.Append('\n');
            }
            else if (c == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 1;
                sb.Append(' ');
            }
            else sb.Append(c);
        }

        return WritePattern().IsMatch(sb.ToString());
    }

    public const string ReadOnlyMessage = @"You are not a member of the CA\PTS-DevSup group, so SqlIsql is read-only for you. Statements that change data are disabled.";
}
