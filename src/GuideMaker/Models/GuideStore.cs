using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GuideMaker.Models;

/// <summary>Saves/opens guides as a .guide file (a zip containing guide.json and the screenshots).</summary>
public static class GuideStore
{
    // Optional members were added in later versions; files without them still open, and older versions ignore
    // the ones they don't know (Rich is the formatted text; Description stays plain text for them).
    private sealed record StepDto(string Description, string? Image, string? AppName,
        string? OriginalImage = null, PixelRect? Crop = null, PixelRect? Highlight = null, StepKind? Kind = null,
        string? Rich = null, int? Level = null, bool? Tip = null, ImageSide? Side = null);
    private sealed record GuideDto(int Version, string Title, List<StepDto> Steps);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }, // "Kind": "Heading" rather than 1
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Save(Guide guide, string path)
    {
        string tmp = path + ".tmp";
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var steps = new List<StepDto>();
            int i = 0;
            foreach (var s in guide.Steps)
            {
                i++;
                string? entryName = null, originalName = null;
                if (!string.IsNullOrEmpty(s.ImagePath) && File.Exists(s.ImagePath))
                {
                    entryName = $"images/step-{i:D3}.png";
                    zip.CreateEntryFromFile(s.ImagePath, entryName, CompressionLevel.NoCompression); // PNG is already compressed
                }
                if (!string.IsNullOrEmpty(s.OriginalImagePath) && File.Exists(s.OriginalImagePath))
                {
                    // Keep the uncropped screenshot so the crop can still be changed after reopening.
                    originalName = $"images/step-{i:D3}-original.png";
                    zip.CreateEntryFromFile(s.OriginalImagePath, originalName, CompressionLevel.NoCompression);
                }
                var blocks = s.Blocks();
                steps.Add(new StepDto(s.Description, entryName, s.AppName, originalName,
                    originalName is null ? null : s.CropRect, s.HighlightRect, s.Kind == StepKind.Step ? null : s.Kind,
                    Rich: s.Kind != StepKind.Heading && RichText.HasFormatting(blocks) ? RichText.Serialize(blocks) : null,
                    Level: s.IsSubsection ? 2 : null,
                    Tip: s.IsTipNote ? true : null,
                    Side: entryName is not null && s.Side != ImageSide.Auto ? s.Side : null));
            }
            var dto = new GuideDto(1, guide.Title, steps);
            var entry = zip.CreateEntry("guide.json");
            using var stream = entry.Open();
            JsonSerializer.Serialize(stream, dto, Json);
        }
        File.Move(tmp, path, overwrite: true);
        guide.FilePath = path;
        guide.IsDirty = false;
    }

    public static Guide Open(string path)
    {
        var guide = new Guide();
        try
        {
            var (title, steps) = ReadSteps(path, guide);
            guide.Title = title;
            foreach (var step in steps) guide.Steps.Add(step);
        }
        catch
        {
            // Nothing will use what was unpacked so far.
            guide.Dispose();
            try { Directory.Delete(guide.WorkFolder, recursive: true); } catch { /* CleanUp gets it later */ }
            throw;
        }
        guide.FilePath = path;
        guide.IsDirty = false;
        return guide;
    }

    /// <summary>
    /// Reads a saved guide's title and steps without adding them anywhere. Screenshots are unpacked into
    /// <paramref name="target"/>'s folder, so the steps can be added to that guide (used to add a saved guide
    /// as a new section).
    /// </summary>
    public static (string Title, List<Step> Steps) ReadSteps(string path, Guide target)
    {
        using var zip = ZipFile.OpenRead(path);
        var jsonEntry = zip.GetEntry("guide.json") ?? throw new InvalidDataException("This is not a Guide Maker file.");
        GuideDto dto;
        using (var s = jsonEntry.Open())
            dto = JsonSerializer.Deserialize<GuideDto>(s, Json) ?? throw new InvalidDataException("The guide file is empty.");

        var steps = new List<Step>();
        foreach (var sd in dto.Steps)
        {
            var step = new Step
            {
                Description = sd.Description, RichText = sd.Rich, AppName = sd.AppName, HighlightRect = sd.Highlight,
                Kind = sd.Kind ?? StepKind.Step, Level = sd.Level ?? 1, IsTip = sd.Tip == true, Side = sd.Side ?? ImageSide.Auto
            };
            if (sd.Image is not null && zip.GetEntry(sd.Image) is { } img)
            {
                string file = target.NewImagePath();
                img.ExtractToFile(file);
                step.ImagePath = file;
            }
            if (sd.OriginalImage is not null && zip.GetEntry(sd.OriginalImage) is { } orig)
            {
                string file = target.NewImagePath();
                orig.ExtractToFile(file);
                step.OriginalImagePath = file;
                step.CropRect = sd.Crop;
            }
            steps.Add(step);
        }
        return (dto.Title, steps);
    }
}
