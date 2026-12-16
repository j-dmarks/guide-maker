using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GuideMaker.Settings;

public enum AfterExport { Ask, Open, ShowInFolder, Nothing }

/// <summary>Light or dark windows. System follows Windows' own setting.</summary>
public enum Appearance { System, Light, Dark }

/// <summary>
/// The user's preferences, kept in %APPDATA%\GuideMaker\settings.json (one file per Windows user,
/// so everyone running the shared exe has their own).
/// </summary>
public sealed class AppSettings
{
    /// <summary>Where Open and Save start. Null: Windows decides (usually the last folder used).</summary>
    public string? GuideFolder { get; set; }

    /// <summary>Where PDF and HTML exports are saved. Null: next to the guide (or in the guide folder).</summary>
    public string? ExportFolder { get; set; }

    /// <summary>Light or dark windows, or follow Windows (the default).</summary>
    public Appearance Appearance { get; set; } = Appearance.System;

    public bool ReopenLastGuide { get; set; }
    public string? LastGuidePath { get; set; }

    public bool CaptureFullScreen { get; set; }
    public bool WebPageOnly { get; set; } = true;
    public bool MinimizeWhileRecording { get; set; } = true;

    /// <summary>Colour of the box drawn around what was clicked, as #RRGGBB, or "None".</summary>
    public string HighlightColor { get; set; } = DefaultHighlight;

    public bool PdfA4 { get; set; }
    public string? PdfFooter { get; set; }

    /// <summary>Colour of a PDF handbook's title band and headings, as #RRGGBB.</summary>
    public string HandbookColor { get; set; } = DefaultHandbookColor;

    /// <summary>Picture shown on a PDF handbook's contents page: a copy kept with the settings (see <see cref="LogoPath"/>).</summary>
    public bool HandbookLogo { get; set; }
    public AfterExport AfterExport { get; set; } = AfterExport.Ask;

    /// <summary>Ask GitHub for a newer version when the app starts (at most once a day).</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }

    public const string DefaultHighlight = "#FF7A00";
    public const string DefaultHandbookColor = "#E06500";
    public const string NoHighlight = "None";

    /// <summary>The settings file. Tests point this somewhere else.</summary>
    public static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GuideMaker", "settings.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch { /* unreadable or from a newer version: start from the defaults */ }
        return new AppSettings();
    }

    /// <summary>Saves the settings. Returns false if the file could not be written (the app carries on).</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
            return true;
        }
        catch { return false; }
    }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();

    /// <summary>Where the handbook logo is kept: a copy, so it still works if the original moves.</summary>
    public static string LogoPath => Path.Combine(Path.GetDirectoryName(FilePath)!, "logo.png");

    /// <summary>The handbook logo to use, or null if there isn't one.</summary>
    public string? UsableLogo() => HandbookLogo && File.Exists(LogoPath) ? LogoPath : null;

    /// <summary>The folder if it is set and can be reached right now, otherwise null.</summary>
    public static string? Usable(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try { return Directory.Exists(folder) ? folder : null; }
        catch { return null; }
    }

    /// <summary>A colour typed as #RRGGBB, RRGGBB or #RGB, as "#RRGGBB"; null if it isn't one.</summary>
    public static string? NormalizeColor(string? text)
    {
        string t = (text ?? "").Trim().TrimStart('#');
        if (t.Length == 3) t = string.Concat(t.Select(c => $"{c}{c}"));
        if (t.Length != 6 || !t.All(Uri.IsHexDigit)) return null;
        return "#" + t.ToUpperInvariant();
    }

    /// <summary>The highlight colour, or null for no highlight.</summary>
    public System.Drawing.Color? Highlight()
    {
        if (string.Equals(HighlightColor, NoHighlight, StringComparison.OrdinalIgnoreCase)) return null;
        try { return System.Drawing.ColorTranslator.FromHtml(HighlightColor); }
        catch { return System.Drawing.ColorTranslator.FromHtml(DefaultHighlight); }
    }
}
