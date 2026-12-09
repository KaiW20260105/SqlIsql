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
