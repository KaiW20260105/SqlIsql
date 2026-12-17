using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SqlIsql.Desktop;

/// <summary>Per-user settings persisted to %APPDATA%\SqlIsql\settings.json. The password is stored only when the user opts in, encrypted with Windows DPAPI (current user).</summary>
public sealed class UserSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string FilePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SqlIsql", "settings.json");

    public string? Server { get; set; }
    public string? Database { get; set; }
    public bool SqlAuthentication { get; set; }
    public string? UserName { get; set; }
    public bool TrustServerCertificate { get; set; } = true;
    public bool Encrypt { get; set; }
    public bool RememberPassword { get; set; }
    public string? ProtectedPassword { get; set; }

    /// <summary>"Unlimited" or a positive integer.</summary>
    public string RowLimit { get; set; } = "1000";

    public string MenuFontFamily { get; set; } = "Segoe UI";
    public double MenuFontSize { get; set; } = 12;
    public string EditorFontFamily { get; set; } = "Consolas";
    public double EditorFontSize { get; set; } = 13;
    public string ResultFontFamily { get; set; } = "Consolas";
    public double ResultFontSize { get; set; } = 12;

    /// <summary>Last window bounds (restore bounds when maximized); null until the window has been closed once.</summary>
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; } = true;

    /// <summary>How many days of (unshared) SQL history to keep; older entries are removed at startup.</summary>
    public int HistoryRetentionDays { get; set; } = 60;
    /// <summary>Version of the app that last ran, used to show what changed since then.</summary>
    public string? LastSeenVersion { get; set; }
    /// <summary>Show table/view/procedure/function name hints while typing.</summary>
    public bool CodeCompletion { get; set; } = true;
    /// <summary>Colours (#RRGGBB or a colour name) for edited and new grid rows.</summary>
    /// <summary>Colour of the current parameter in the code completion parameter tip.</summary>
    public string ParameterColor { get; set; } = EditColors.DefaultParameter;
    public string ModifiedRowColor { get; set; } = EditColors.DefaultModifiedRow;
    public string ModifiedFieldColor { get; set; } = EditColors.DefaultModifiedField;
    public string NewRowColor { get; set; } = EditColors.DefaultNewRow;
    public bool ModifiedFieldBold { get; set; } = true;

    public const double MinFontSize = 6;
    public const double MaxFontSize = 72;

    public static double ClampFontSize(double size) => double.IsNaN(size) ? 12 : Math.Clamp(size, MinFontSize, MaxFontSize);

    public void SetPassword(string? password)
    {
        ProtectedPassword = RememberPassword ? Protect(password) : null;
    }

    public string? GetPassword() => RememberPassword ? Unprotect(ProtectedPassword) : null;

    /// <summary>"SqlServer" or "Asa" (SQL Anywhere through ODBC).</summary>
    public string DatabaseType { get; set; } = "SqlServer";
    public bool AsaUseHost { get; set; }
    public string? AsaHost { get; set; }
    public string? AsaServerName { get; set; }
    public string? AsaDatabaseName { get; set; }
    public string? AsaExtraParams { get; set; }
    public string? AsaInitSql { get; set; }
    public string? AsaProtectedInitSql { get; set; }

    /// <summary>Init SQL (may hold an authentication signature): kept encrypted for this Windows user and never shown in the UI.</summary>
    public string? GetAsaInitSql()
    {
        var sql = Unprotect(AsaProtectedInitSql);
        if (!string.IsNullOrWhiteSpace(sql)) return sql;
        sql = FindInstalledInitSql();
        if (sql is not null) { AsaProtectedInitSql = Protect(sql); Save(); }
        return sql;
    }

    /// <summary>Looks for the authentication statement in an installed Propel / Nexxsys app config on this PC.</summary>
    private static string? FindInstalledInitSql()
    {
        var pattern = new System.Text.RegularExpressions.Regex(@"SET TEMPORARY OPTION CONNECTION_AUTHENTICATION\s*=\s*'[^']*'", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var dir in new[] { @"C:\Nexxsys", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Propharm") })
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "*.config", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }))
                {
                    var m = pattern.Match(File.ReadAllText(file));
                    if (m.Success) return m.Value;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        return null;
    }
    public string? AsaDsnName { get; set; }
    public string? AsaDsnFile { get; set; }
    public bool AsaUseFile { get; set; }
    public string? AsaUserId { get; set; }
    public bool AsaRememberPassword { get; set; }
    public string? AsaProtectedPassword { get; set; }

    public void SetAsaPassword(string? password)
    {
        AsaProtectedPassword = AsaRememberPassword ? Protect(password) : null;
    }

    public string? GetAsaPassword() => AsaRememberPassword ? Unprotect(AsaProtectedPassword) : null;

    /// <summary>Remembered logins, so several users (e.g. a support and a DBA account) can be switched between.</summary>
    public List<SavedLogin> SavedLogins { get; set; } = [];

    public sealed class SavedLogin
    {
        public string Kind { get; set; } = "";
        public string User { get; set; } = "";
        public string? ProtectedPassword { get; set; }
    }

    public List<string> LoginUsers(string kind)
    {
        var users = SavedLogins.Where(l => l.Kind == kind).Select(l => l.User).ToList();
        var legacy = kind == "Asa" ? (AsaRememberPassword ? AsaUserId : null) : (RememberPassword ? UserName : null);
        if (!string.IsNullOrWhiteSpace(legacy) && !users.Contains(legacy, StringComparer.OrdinalIgnoreCase)) users.Add(legacy);
        return users.OrderBy(u => u, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The remembered password for this user, or null when none is stored.</summary>
    public string? GetLoginPassword(string kind, string user)
    {
        if (SavedLogins.FirstOrDefault(l => l.Kind == kind && l.User.Equals(user, StringComparison.OrdinalIgnoreCase)) is { } l)
            return Unprotect(l.ProtectedPassword);
        return kind == "Asa"
            ? (AsaRememberPassword && string.Equals(AsaUserId, user, StringComparison.OrdinalIgnoreCase) ? GetAsaPassword() : null)
            : (RememberPassword && string.Equals(UserName, user, StringComparison.OrdinalIgnoreCase) ? GetPassword() : null);
    }

    public void SetLogin(string kind, string user, string? password, bool remember)
    {
        if (string.IsNullOrWhiteSpace(user)) return;
        SavedLogins.RemoveAll(l => l.Kind == kind && l.User.Equals(user, StringComparison.OrdinalIgnoreCase));
        if (remember) SavedLogins.Add(new SavedLogin { Kind = kind, User = user, ProtectedPassword = Protect(password) });
    }

    private static string? Protect(string? password) =>
        string.IsNullOrEmpty(password) ? null
            : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser));

    private static string? Unprotect(string? protectedValue)
    {
        if (string.IsNullOrEmpty(protectedValue)) return null;
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public static UserSettings Load()
    {
        var s = LoadFile();
        // Older versions kept a single remembered login per database type; carry it into the list.
        if (s.RememberPassword && !string.IsNullOrWhiteSpace(s.UserName) && s.ProtectedPassword is not null
            && !s.SavedLogins.Any(l => l.Kind == "Sql" && l.User.Equals(s.UserName, StringComparison.OrdinalIgnoreCase)))
            s.SavedLogins.Add(new SavedLogin { Kind = "Sql", User = s.UserName, ProtectedPassword = s.ProtectedPassword });
        if (s.AsaRememberPassword && !string.IsNullOrWhiteSpace(s.AsaUserId) && s.AsaProtectedPassword is not null
            && !s.SavedLogins.Any(l => l.Kind == "Asa" && l.User.Equals(s.AsaUserId, StringComparison.OrdinalIgnoreCase)))
            s.SavedLogins.Add(new SavedLogin { Kind = "Asa", User = s.AsaUserId, ProtectedPassword = s.AsaProtectedPassword });
        if (!string.IsNullOrWhiteSpace(s.AsaInitSql))
        {
            s.AsaProtectedInitSql = Protect(s.AsaInitSql.Trim());
            s.AsaInitSql = null;
            s.Save();
        }
        return s;
    }

    private static UserSettings LoadFile()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath)) ?? new UserSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new UserSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
