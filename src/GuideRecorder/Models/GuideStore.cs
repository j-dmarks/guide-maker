using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace GuideRecorder.Models;

/// <summary>Saves/opens guides as a .guide file (a zip containing guide.json and the screenshots).</summary>
public static class GuideStore
{
    // Optional members were added in later versions; files without them still open.
    private sealed record StepDto(string Description, string? Image, string? AppName,
        string? OriginalImage = null, PixelRect? Crop = null, PixelRect? Highlight = null);
    private sealed record GuideDto(int Version, string Title, List<StepDto> Steps);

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
                steps.Add(new StepDto(s.Description, entryName, s.AppName, originalName,
                    originalName is null ? null : s.CropRect, s.HighlightRect));
            }
            var dto = new GuideDto(1, guide.Title, steps);
            var entry = zip.CreateEntry("guide.json");
            using var stream = entry.Open();
            JsonSerializer.Serialize(stream, dto, new JsonSerializerOptions { WriteIndented = true });
        }
        File.Move(tmp, path, overwrite: true);
        guide.FilePath = path;
        guide.IsDirty = false;
    }

    public static Guide Open(string path)
    {
        var guide = new Guide();
        using var zip = ZipFile.OpenRead(path);
        var jsonEntry = zip.GetEntry("guide.json") ?? throw new InvalidDataException("This is not a Guide Recorder file.");
        GuideDto dto;
        using (var s = jsonEntry.Open())
            dto = JsonSerializer.Deserialize<GuideDto>(s) ?? throw new InvalidDataException("The guide file is empty.");

        guide.Title = dto.Title;
        foreach (var sd in dto.Steps)
        {
            var step = new Step { Description = sd.Description, AppName = sd.AppName, HighlightRect = sd.Highlight };
            if (sd.Image is not null && zip.GetEntry(sd.Image) is { } img)
            {
                string target = guide.NewImagePath();
                img.ExtractToFile(target);
                step.ImagePath = target;
            }
            if (sd.OriginalImage is not null && zip.GetEntry(sd.OriginalImage) is { } orig)
            {
                string target = guide.NewImagePath();
                orig.ExtractToFile(target);
                step.OriginalImagePath = target;
                step.CropRect = sd.Crop;
            }
            guide.Steps.Add(step);
        }
        guide.FilePath = path;
        guide.IsDirty = false;
        return guide;
    }
}
