using System.IO;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>A run of description text; quoted names ("Save") are shown in bold in every export.</summary>
public readonly record struct TextRun(string Text, bool Bold);

/// <summary>
/// Plain data snapshot of a step so exports can run off the UI thread. <see cref="Blocks"/> is the formatted text
/// (the plain description as paragraphs when there's no formatting); <see cref="Level"/> is 2 for a sub-section
/// heading; <see cref="IsTip"/> marks text shown as a tip; <see cref="Side"/> is where the screenshot goes.
/// </summary>
public sealed record ExportStep(int Number, string Description, string? ImagePath, StepKind Kind = StepKind.Step,
    IReadOnlyList<Block>? Blocks = null, int Level = 1, bool IsTip = false, ImageSide Side = ImageSide.Auto)
{
    public IReadOnlyList<Block> Text => Blocks ?? RichText.FromPlain(Description);
    public bool IsSubsection => Kind == StepKind.Heading && Level == 2;

    /// <summary>The screenshot goes beside the text (on the left or right) rather than under it.</summary>
    public bool IsBeside => Side is ImageSide.Left or ImageSide.Right && ExportCommon.HasImage(this);

    /// <summary>Alt text for the screenshot.</summary>
    public string ImageAlt => Kind == StepKind.Step ? $"Step {Number}" : "Screenshot";
}

public abstract record TextNode;
public sealed record ParagraphNode(Block Block) : TextNode;
public sealed record ListNode(BlockKind Kind, List<ListItemNode> Items) : TextNode;
public sealed record ListItemNode(Block Block, List<ListNode> Lists);

public sealed record ExportGuide(string Title, IReadOnlyList<ExportStep> Steps)
{
    public static ExportGuide From(Guide g) =>
        new(g.Title, g.Steps.Select(s => new ExportStep(s.Number, s.Description, s.Kind == StepKind.Heading ? null : s.ImagePath, s.Kind,
            s.Kind == StepKind.Heading ? null : s.Blocks(), s.Kind == StepKind.Heading ? s.Level : 1, s.IsTipNote, s.Side)).ToList());

    public int StepCount => Steps.Count(s => s.Kind == StepKind.Step);
    public int SectionCount => Steps.Count(s => s.Kind == StepKind.Heading);
}

public static class ExportCommon
{
    /// <summary>Widest an image is shown in email/HTML, in CSS pixels.</summary>
    public const int MaxImageWidth = 640;

    /// <summary>
    /// A block's text ready to export: quoted names in plain text ("Save") become bold, as they always have.
    /// With <paramref name="dropQuotes"/> the quote marks go (the handbook style shows the name in bold instead).
    /// </summary>
    public static List<Span> Emphasize(Block block, bool dropQuotes = false)
    {
        var result = new List<Span>();
        foreach (var span in block.Spans)
        {
            if (span.Bold) { result.Add(span); continue; }
            foreach (var run in Runs(span.Text))
            {
                string text = run.Bold && dropQuotes && run.Text.Length >= 2 ? run.Text[1..^1] : run.Text;
                result.Add(span with { Text = text, Bold = run.Bold });
            }
        }
        return RichText.Merge(result);
    }

    /// <summary>
    /// Formatted text as paragraphs and (nested) lists, for formats with real lists such as HTML: an item's
    /// indented items become a list inside it.
    /// </summary>
    public static List<TextNode> Tree(IEnumerable<Block> blocks)
    {
        var result = new List<TextNode>();
        var open = new List<ListNode>(); // the list open at each level
        foreach (var b in blocks)
        {
            if (!b.IsListItem) { open.Clear(); result.Add(new ParagraphNode(b)); continue; }
            int level = Math.Min(b.Level, open.Count);
            while (open.Count > level + 1) open.RemoveAt(open.Count - 1);
            if (open.Count == level + 1 && open[level].Kind != b.Kind) open.RemoveAt(level);
            if (open.Count == level)
            {
                var list = new ListNode(b.Kind, new());
                if (level == 0) result.Add(list);
                else open[level - 1].Items[^1].Lists.Add(list);
                open.Add(list);
            }
            open[level].Items.Add(new ListItemNode(b, new()));
        }
        return result;
    }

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

    /// <summary>
    /// In a PDF, text longer than this goes above its screenshot even if the screenshot was put beside it: a row of
    /// text and picture side by side can't break across pages.
    /// </summary>
    public const int PdfBesideMaxTextLength = 1500;

    /// <summary>The screenshot goes beside the text in a PDF.</summary>
    public static bool PdfBeside(ExportStep s) => s.IsBeside && s.Description.Length <= PdfBesideMaxTextLength;

    /// <summary>Widest a screenshot beside the text is shown in emails and web pages, in pixels.</summary>
    public const int BesideImageWidth = 300;

    /// <summary>
    /// Width in inches to show a screenshot in a PDF: its size at 96 dpi, so small dialogs aren't blown up, but no
    /// wider than <paramref name="maxWidthIn"/> and no taller than <paramref name="maxHeightIn"/>.
    /// </summary>
    public static double PdfWidthIn(string path, double maxWidthIn, double maxHeightIn)
    {
        var (pw, ph) = PngSize(path);
        double aspect = pw > 0 && ph > 0 ? ph / (double)pw : 9.0 / 16.0;
        double widthIn = Math.Min(maxWidthIn, pw > 0 ? pw / 96.0 : maxWidthIn);
        if (widthIn * aspect > maxHeightIn) widthIn = maxHeightIn / aspect;
        return widthIn;
    }

    /// <summary>Display size for an image, scaled down to <paramref name="maxWidth"/> keeping aspect ratio.</summary>
    public static (int Width, int Height) FitWidth(string path, int maxWidth)
    {
        var (w, h) = PngSize(path);
        if (w <= 0 || h <= 0) return (maxWidth, maxWidth * 9 / 16);
        if (w <= maxWidth) return (w, h);
        return (maxWidth, (int)Math.Round(h * (double)maxWidth / w));
    }
}
