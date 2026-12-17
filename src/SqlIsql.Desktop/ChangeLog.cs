using System.Text.RegularExpressions;

namespace SqlIsql.Desktop;

/// <summary>User-facing release notes. Add a new entry (newest first) with the version that ships the change.</summary>
public static class ChangeLog
{
    public sealed record Release(Version Version, string[] Items);

    private static readonly Release[] Releases =
    [
        new(new Version(1, 0, 350, 2),
        [
            "SQL Anywhere: if no authentication is stored on this PC, it is picked up (and kept encrypted) from an installed Nexxsys / Propel app config, so Apply to Database works on stores. Apply also reports the Authenticated state if it fails.",
        ]),
        new(new Version(1, 0, 350, 1),
        [
            "Fixed: connecting through the Store PID picker (F11) did not apply the stored authentication, causing 'Authentication violation' on Apply to Database.",
        ]),
        new(new Version(1, 0, 349, 5),
        [
            "SQL History: the Database column now says whether each entry ran on Sybase (SQL Anywhere) or SQL Server.",
        ]),
        new(new Version(1, 0, 349, 4),
        [
            "SQL History: new checkbox on the History tab shows everything you ran on this machine on any connection. The list shows the PID / connection and the database each statement ran against.",
        ]),
        new(new Version(1, 0, 349, 3),
        [
            "Access control: only members of the CA\\PTS-DevSup group can change data. Everyone else gets a read-only SqlIsql: result grids are not editable and INSERT / UPDATE / DELETE statements are blocked.",
        ]),
        new(new Version(1, 0, 349, 2),
        [
            "SQL Anywhere connect: servers that need SET TEMPORARY OPTION CONNECTION_AUTHENTICATION get it applied automatically after connecting. The value is stored encrypted and is never shown in the app.",
        ]),
        new(new Version(1, 0, 349, 1),
        [
            "Result grid: clicking a column header sorts numeric columns by value (1, 2, 6, 10, 36) instead of as text.",
        ]),
        new(new Version(1, 0, 348, 3),
        [
            "Result grid: Ctrl + mouse wheel zooms in / out and Shift + mouse wheel scrolls sideways.",
        ]),
        new(new Version(1, 0, 348, 2),
        [
            "The title bar and status bar show the store's province code after the PID and store name.",
        ]),
        new(new Version(1, 0, 348, 1),
        [
            "Result grid: right-click > Generate creates INSERT, UPDATE or DELETE scripts (enabled when the result comes from one table).",
            "Bookmark selected editor text (right-click > Bookmark Selection). In the F4 window, Bookmarks is the first tab, the top and bottom panes can be resized and a bookmark's SQL can be edited.",
            "Execute and Run Selected are both disabled while a script runs.",
            "Ctrl + mouse wheel scrolls a result grid sideways.",
            "Connect (F11) opens Connect by Store PID when the Store Exports spreadsheet is present; Ctrl+F11 opens the normal Sybase / SQL Server connect window.",
            "Store Machines (Ctrl+Shift+M, toolbar button and Connection menu, shown only when the spreadsheet is present) lists machines of any PID with a PID filter.",
            "SQL Anywhere connect window: optional extra connection parameters (for example AUTH=...).",
        ]),
        new(new Version(1, 0, 342, 600),
        [
            "New Edit menu: Undo, Redo, Cut, Copy, Paste, Delete, Find/Replace (Ctrl+F), Find Next (F3), Go To line (Ctrl+G) and Open Text Completer (Ctrl+Space).",
            "The Connect window remembers several users (for example nexxsyssup and dba) and fills in the saved password when you pick one.",
            "Connect by Store PID: a ... button on each row lists every machine of that PID (IP, memory, free space, hardware, OS) and can map its C_Drive share to a free drive letter.",
            "Title bar, tab header and status bar show the account that is connected.",
        ]),
        new(new Version(1, 0, 341, 1000),
        [
            "Connecting by IP (new connection, reconnect or clone) automatically recognizes the store PID from the store export, and shows it in the title bar, tab header and status bar.",
        ]),
        new(new Version(1, 0, 341, 830),
        [
            "Parameter tip lists one parameter per row; the current one is shown in red (color configurable in View > Edit Colors).",
        ]),
        new(new Version(1, 0, 341, 822),
        [
            "Code completion shows a procedure/function's parameters (name, type, OUT/OUTPUT) after you complete its name or type \"(\"; the current parameter is bold.",
            "Completion list is wider so full object names fit.",
            "Bit values show as 1 / 0 instead of True / False.",
        ]),
        new(new Version(1, 0, 341, 605),
        [
            "What's New window: after an update, shows what changed since the version you last used (Help > What's New).",
            "Dropping a column header into the editor leaves the cursor after the text instead of selecting it.",
        ]),
        new(new Version(1, 0, 340, 1032),
        [
            "SQL History: new Shared column with icons (just me / all users) and default column widths.",
            "Code completion closes its list when there is nothing left to offer.",
        ]),
        new(new Version(1, 0, 340, 1012),
        [
            "Changes made by editing the result grid are saved to SQL history.",
            "Commit and Rollback are disabled when there is nothing to commit.",
        ]),
        new(new Version(1, 0, 340, 1006),
        [
            "Share SQL with all of your own connections or with every Windows user on the machine (SQL History > Share...).",
            "SQL History records duration and rows returned/affected for each script.",
        ]),
        new(new Version(1, 0, 340, 914),
        [
            "Drag tabs to reorder them; the + tab always stays last.",
            "Tabs are tinted by database; tabs on the same database share a color.",
        ]),
        new(new Version(1, 0, 340, 834),
        [
            "Edited rows are light pink with bold blue edited fields; new rows are light green. Changes show as soon as a field loses focus.",
            "View > Edit Colors lets you pick these colors and fonts from a palette.",
        ]),
        new(new Version(1, 0, 340, 795),
        [
            "Code completion for table, view, procedure and function names (SQL Server and Sybase). Enter or Tab accepts; View > Code Completion turns it off.",
            "F7 / F8 lookups start from the word at the cursor.",
        ]),
        new(new Version(1, 0, 340, 704),
        [
            "New application icon and an SQL Server tab icon.",
            "SQL History (F4) per connection with a configurable retention period.",
            "Auto Row Height option, column width limit, and drag a column header into the editor.",
            "Faster Sybase result fetching.",
        ]),
    ];

    public static Version? CurrentVersion()
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var text = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        var m = text is null ? null : Regex.Match(text, @"^\d+(\.\d+){1,3}");
        return m is { Success: true } && Version.TryParse(m.Value, out var v) ? v : asm.GetName().Version;
    }

    /// <summary>Releases newer than <paramref name="last"/> (all of them when null) up to and including <paramref name="current"/>, newest first.</summary>
    public static List<Release> Since(Version? last, Version current) =>
        Releases.Where(r => (last is null || r.Version > last) && r.Version <= current).OrderByDescending(r => r.Version).ToList();
}
