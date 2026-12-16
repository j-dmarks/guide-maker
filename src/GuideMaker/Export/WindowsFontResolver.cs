using System.IO;
using PdfSharp.Fonts;

namespace GuideMaker.Export;

/// <summary>Resolves PDF fonts from C:\Windows\Fonts (Segoe UI, falling back to Arial).</summary>
internal sealed class WindowsFontResolver : IFontResolver
{
    private static readonly string FontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

    // family -> regular, bold, italic, bold italic
    private static readonly Dictionary<string, string[]> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Segoe UI"] = new[] { "segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf" },
        ["Arial"] = new[] { "arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf" },
        ["Calibri"] = new[] { "calibri.ttf", "calibrib.ttf", "calibrii.ttf", "calibriz.ttf" },
        ["Courier New"] = new[] { "cour.ttf", "courbd.ttf", "couri.ttf", "courbi.ttf" },
        ["Times New Roman"] = new[] { "times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf" },
        [IconFont] = new[] { "segmdl2.ttf", "segmdl2.ttf", "segmdl2.ttf", "segmdl2.ttf" },
    };

    /// <summary>Windows' icon font (Windows 10 and 11), used for the lightbulb on tips.</summary>
    public const string IconFont = "Segoe MDL2 Assets";

    public static bool HasIconFont => File.Exists(Path.Combine(FontsDir, "segmdl2.ttf"));

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        int index = (bold ? 1 : 0) + (italic ? 2 : 0);
        foreach (var family in new[] { familyName, "Segoe UI", "Arial" })
        {
            if (!Families.TryGetValue(family, out var files)) continue;
            string file = files[index];
            if (File.Exists(Path.Combine(FontsDir, file))) return new FontResolverInfo(file);
            if (File.Exists(Path.Combine(FontsDir, files[0])))
                return new FontResolverInfo(files[0], bold, italic); // simulate the style
        }
        return null;
    }

    public byte[]? GetFont(string faceName)
    {
        string path = Path.Combine(FontsDir, faceName);
        return File.Exists(path) ? File.ReadAllBytes(path) : null;
    }
}
