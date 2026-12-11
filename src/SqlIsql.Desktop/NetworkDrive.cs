using System.IO;
using System.Runtime.InteropServices;

namespace SqlIsql.Desktop;

/// <summary>Maps a store machine's C_Drive share to a free local drive letter (like NET USE) with built-in credentials the user never sees.</summary>
public static class NetworkDrive
{
    private const string ShareName = "C_Drive";
    private const string ShareUser = "Pharm1";
    private const string SharePassword = "Pharm234";

    public static string SharePath(string host) => $@"\\{host}\{ShareName}";

    /// <summary>Drive letters (e.g. "V:") that are not used by any local, removable or mapped drive, Z down to D.</summary>
    public static List<string> FreeLetters()
    {
        var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
        return Enumerable.Range('D', 'Z' - 'D' + 1).Select(c => (char)c).Where(c => !used.Contains(c)).Reverse().Select(c => $"{c}:").ToList();
    }

    /// <summary>Returns null on success, otherwise a readable error.</summary>
    public static string? Map(string drive, string host)
    {
        var resource = new NetResource { Type = 1, LocalName = drive, RemoteName = SharePath(host) };
        var rc = WNetAddConnection2(ref resource, SharePassword, ShareUser, 0);
        return rc == 0 ? null : $"{new System.ComponentModel.Win32Exception(rc).Message} (error {rc})"
            + (rc == 67 ? $" - the machine answered but has no share named {ShareName}." : rc == 53 ? " - the machine is not reachable from this PC." : "");
    }

    /// <summary>Names the mapped drive in Explorer (the per-user MountPoints2 label Explorer reads for network shares).</summary>
    public static void SetLabel(string host, string label)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                $@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\##{host}#{ShareName}");
            key.SetValue("_LabelFromDesktopINI", label);
            key.SetValue("_CommentFromDesktopINI", "");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { }
    }

    /// <summary>Renames the drive through the Windows shell, the same call Explorer's Rename uses.</summary>
    public static bool RenameViaShell(string drive, string label)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type is null) return false;
            dynamic shell = Activator.CreateInstance(type)!;
            dynamic folder = shell.NameSpace(drive + "\\");
            if (folder is null) return false;
            folder.Self.Name = label;
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException) { return false; }
    }

    /// <summary>Tells Explorer to re-read drive names so a label set after mapping shows without a restart.</summary>
    public static void RefreshExplorer(string drive)
    {
        var path = Marshal.StringToHGlobalUni(drive + "\\");
        try
        {
            SHChangeNotify(0x00001000 /* SHCNE_UPDATEDIR... */, 0x0005 /* SHCNF_PATHW */, path, IntPtr.Zero);
            SHChangeNotify(0x00002000 /* SHCNE_UPDATEITEM */, 0x0005, path, IntPtr.Zero);
            SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }
        finally { Marshal.FreeHGlobal(path); }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope;
        public int Type;
        public int DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
    private static extern int WNetAddConnection2(ref NetResource resource, string password, string username, int flags);
}
