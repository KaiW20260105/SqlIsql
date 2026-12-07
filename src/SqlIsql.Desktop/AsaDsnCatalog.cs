using Microsoft.Win32;

namespace SqlIsql.Desktop;

/// <summary>Lists ODBC data source names from the 64-bit registry view (this app is x64), preferring SQL Anywhere / Sybase drivers.</summary>
public static class AsaDsnCatalog
{
    /// <summary>The newest installed 64-bit SQL Anywhere / Adaptive Server Anywhere ODBC driver, or null. Other products (for example "SQL Anywhere - Oracle") are ignored.</summary>
    public static string? FindDriver()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(@"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers");
            return key is null ? null : PickDriver(key.GetValueNames());
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return null;
        }
    }

    public static string? PickDriver(IEnumerable<string> driverNames)
    {
        var rx = new System.Text.RegularExpressions.Regex(@"^(?:(?:SAP |Sybase )?SQL Anywhere|Adaptive Server Anywhere) (\d+(?:\.\d+)?)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return driverNames
            .Select(n => (Name: n, Match: rx.Match(n.Trim())))
            .Where(x => x.Match.Success)
            .OrderByDescending(x => double.Parse(x.Match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Select(x => x.Name)
            .FirstOrDefault();
    }

    public static List<string> ListNames()
    {
        var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = baseKey.OpenSubKey(@"SOFTWARE\ODBC\ODBC.INI\ODBC Data Sources");
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                    all.TryAdd(name, key.GetValue(name)?.ToString() ?? "");
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
            {
            }
        }

        var asa = all.Where(kv => kv.Value.Contains("SQL Anywhere", StringComparison.OrdinalIgnoreCase)
                                  || kv.Value.Contains("Sybase", StringComparison.OrdinalIgnoreCase)
                                  || kv.Value.Contains("Adaptive Server Anywhere", StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
        var result = asa.Count > 0 ? asa : all.Keys.ToList();
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }
}
