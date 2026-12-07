using Microsoft.Data.SqlClient;

namespace SqlIsql.Desktop;

/// <summary>Database selection helpers for an open SQL Server connection.</summary>
public static class DatabaseChooser
{
    public const string PreferredDatabase = "Nexxsys";

    /// <summary>Switches to Nexxsys when it exists and is accessible, otherwise master. Returns the database now in use.</summary>
    public static async Task<string> UseDefaultAsync(SqlConnection connection)
    {
        await using var cmd = new SqlCommand(
            $"SELECT CASE WHEN DB_ID(N'{PreferredDatabase}') IS NOT NULL AND HAS_DBACCESS(N'{PreferredDatabase}') = 1 THEN N'{PreferredDatabase}' ELSE N'master' END", connection);
        var target = (string?)await cmd.ExecuteScalarAsync() ?? "master";
        if (!string.Equals(connection.Database, target, StringComparison.OrdinalIgnoreCase)) await connection.ChangeDatabaseAsync(target);
        return connection.Database;
    }

    /// <summary>Online databases the login can access.</summary>
    public static async Task<List<string>> ListAsync(SqlConnection connection)
    {
        var names = new List<string>();
        await using var cmd = new SqlCommand("SELECT name FROM sys.databases WHERE state = 0 AND HAS_DBACCESS(name) = 1 ORDER BY name", connection);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) names.Add(reader.GetString(0));
        return names;
    }
}
