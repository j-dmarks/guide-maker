using System.IO;

namespace GuideMaker.Models;

/// <summary>
/// The folders under %TEMP%\GuideMaker where open guides keep their screenshots (one per guide, named by a GUID),
/// and cleaning up the ones no copy of Guide Maker uses any more.
/// </summary>
public static class WorkFolders
{
    public static string Root => Path.Combine(Path.GetTempPath(), "GuideMaker");

    /// <summary>
    /// Held open, without sharing, for as long as a guide is open. Windows deletes it when the guide lets go of it,
    /// or when Guide Maker closes in any way, crashes included. While it's there and can't be opened, the folder is in use.
    /// </summary>
    private const string InUseFile = "in-use";

    /// <summary>
    /// How long a closed guide's screenshots are kept. A guide copied with Copy all still reads its pictures from
    /// here when it's pasted into Outlook or Word, even after the guide is closed.
    /// </summary>
    public static readonly TimeSpan KeepClosedFor = TimeSpan.FromDays(2);

    /// <summary>Marks <paramref name="folder"/> as in use until the returned stream is disposed (null if that failed).</summary>
    internal static FileStream? Claim(string folder)
    {
        try
        {
            return new FileStream(Path.Combine(folder, InUseFile), FileMode.Create, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose);
        }
        catch { return null; }
    }

    /// <summary>
    /// Called when a guide is closed or replaced: deletes its folder if there's nothing in it, otherwise notes the
    /// time, because unpacked screenshots keep the dates they had in the .guide file.
    /// </summary>
    internal static void Release(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            else Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        }
        catch { /* best effort: CleanUp gets it later */ }
    }

    /// <summary>
    /// Deletes the folders of guides that aren't open in any copy of Guide Maker and haven't changed for
    /// <paramref name="keepFor"/>. Folders from older versions have no in-use file, so for them the age is all there is
    /// to go on. Returns how many were deleted.
    /// </summary>
    public static int CleanUp(TimeSpan keepFor)
    {
        int deleted = 0;
        try
        {
            if (!Directory.Exists(Root)) return 0;
            var now = DateTime.UtcNow;
            foreach (var dir in Directory.EnumerateDirectories(Root))
            {
                try
                {
                    if (!IsGuideFolderName(Path.GetFileName(dir)) || InUse(dir) || now - LastChange(dir) < keepFor) continue;
                    Directory.Delete(dir, recursive: true);
                    deleted++;
                }
                catch { /* in use after all, or not allowed: leave it */ }
            }
        }
        catch { /* the folder can't be listed: nothing to do */ }
        return deleted;
    }

    /// <summary>Only folders Guide Maker made: 32 hex digits, as Guid.ToString("N") writes them.</summary>
    private static bool IsGuideFolderName(string name) => name.Length == 32 && name.All(Uri.IsHexDigit);

    private static bool InUse(string dir)
    {
        string file = Path.Combine(dir, InUseFile);
        if (!File.Exists(file)) return false;
        try
        {
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            return false; // left over after a power cut: nobody has it open
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; } // being deleted as its guide closes
    }

    /// <summary>The latest time the folder or anything in it changed.</summary>
    private static DateTime LastChange(string dir)
    {
        var latest = Directory.GetLastWriteTimeUtc(dir);
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var t = File.GetLastWriteTimeUtc(f);
            if (t > latest) latest = t;
        }
        return latest;
    }
}
