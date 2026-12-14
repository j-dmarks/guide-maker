using System.IO;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>A run of description text; quoted names ("Save") are shown in bold in every export.</summary>
public readonly record struct TextRun(string Text, bool Bold);

/// <summary>Plain data snapshot of a guide so exports can run off the UI thread.</summary>
public sealed record ExportStep(int Number, string Description, string? ImagePath, StepKind Kind = StepKind.Step);
public sealed record ExportGuide(string Title, IReadOnlyList<ExportStep> Steps)
{
    public static ExportGuide From(Guide g) =>
        new(g.Title, g.Steps.Select(s => new ExportStep(s.Number, s.Description, s.ImagePath, s.Kind)).ToList());

    public int StepCount => Steps.Count(s => s.Kind == StepKind.Step);
    public int SectionCount => Steps.Count(s => s.Kind == StepKind.Heading);
}

public static class ExportCommon
{
    /// <summary>Widest an image is shown in email/HTML, in CSS pixels.</summary>
    public const int MaxImageWidth = 640;

    public static IEnumerable<TextRun> Runs(string text)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            int open = text.IndexOf('"', pos);
            int close = open >= 0 ? text.IndexOf('"', open + 1) : -1;
            if (open < 0 || close < 0)
            {
                yield return new TextRun(text[pos..], false);
                yield break;
            }
            if (open > pos) yield return new TextRun(text[pos..open], false);
            yield return new TextRun(text[open..(close + 1)], true);
            pos = close + 1;
        }
    }

    /// <summary>Reads width/height from a PNG header without decoding the image.</summary>
    public static (int Width, int Height) PngSize(string path)
    {
        using var fs = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        if (fs.Read(header) < 24) return (0, 0);
        int w = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        int h = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        return (w, h);
    }

    public static bool HasImage(ExportStep s) => !string.IsNullOrEmpty(s.ImagePath) && File.Exists(s.ImagePath);

    /// <summary>Display size for an image, scaled down to <paramref name="maxWidth"/> keeping aspect ratio.</summary>
    public static (int Width, int Height) FitWidth(string path, int maxWidth)
    {
        var (w, h) = PngSize(path);
        if (w <= 0 || h <= 0) return (maxWidth, maxWidth * 9 / 16);
        if (w <= maxWidth) return (w, h);
        return (maxWidth, (int)Math.Round(h * (double)maxWidth / w));
    }
}
