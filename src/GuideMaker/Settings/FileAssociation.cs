using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GuideMaker.Settings;

/// <summary>
/// Makes double-clicking a .guide file open Guide Maker, for the current Windows user only
/// (HKEY_CURRENT_USER, so no administrator rights are needed).
/// </summary>
public static class FileAssociation
{
    public const string Extension = ".guide";
    public const string ProgId = "GuideMaker.Guide";

    /// <summary>The registry key that holds the file types. Tests point this somewhere else.</summary>
    public static string ClassesKey { get; set; } = @"Software\Classes";

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    private const int SHCNE_ASSOCCHANGED = 0x08000000;

    public static void Register(string exePath)
    {
        using var classes = Registry.CurrentUser.CreateSubKey(ClassesKey);
        using (var ext = classes.CreateSubKey(Extension))
        {
            ext.SetValue("", ProgId);
            using var openWith = ext.CreateSubKey("OpenWithProgids");
            openWith.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }
        using (var prog = classes.CreateSubKey(ProgId))
        {
            prog.SetValue("", "Guide Maker guide");
            using (var icon = prog.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{exePath}\",0");
            using (var cmd = prog.CreateSubKey(@"shell\open\command")) cmd.SetValue("", $"\"{exePath}\" \"%1\"");
        }
        SHChangeNotify(SHCNE_ASSOCCHANGED, 0, IntPtr.Zero, IntPtr.Zero); // refresh Explorer's icons
    }

    /// <summary>The exe that .guide files are registered to open with, or null if none.</summary>
    public static string? RegisteredExe()
    {
        using var cmd = Registry.CurrentUser.OpenSubKey($@"{ClassesKey}\{ProgId}\shell\open\command");
        if (cmd?.GetValue("") is not string command) return null;
        // "C:\path\GuideMaker.exe" "%1"
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }
        return command.Split(' ')[0];
    }
}
