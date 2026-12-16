using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>Page size and footer for a PDF export.</summary>
/// <param name="A4">A4 paper instead of US Letter.</param>
/// <param name="Footer">Extra footer line on every page, such as a company name and support number.</param>
public sealed record PdfOptions(bool A4 = false, string? Footer = null);

/// <summary>Renders a guide to PDF with MigraDoc (PDFsharp, MIT licensed).</summary>
public static class PdfExporter
{
    static PdfExporter()
    {
        // Let PDFsharp use the fonts installed in Windows (Segoe UI, Arial, ...).
        GlobalFontSettings.FontResolver ??= new WindowsFontResolver();
    }

    public static void Save(ExportGuide guide, string path) => Save(guide, path, new PdfOptions());

    public static void Save(ExportGuide guide, string path, PdfOptions options)
    {
        var doc = new Document();
        doc.Info.Title = guide.Title;
        doc.Info.Author = Environment.UserName;

        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Segoe UI";
        normal.Font.Size = 11;

        var section = doc.AddSection();
        var ps = section.PageSetup;
        ps.PageFormat = options.A4 ? PageFormat.A4 : PageFormat.Letter;
        ps.TopMargin = ps.BottomMargin = Unit.FromInch(0.75);
        ps.LeftMargin = ps.RightMargin = Unit.FromInch(0.75);

        var (pageWidthIn, pageHeightIn) = options.A4 ? (8.27, 11.69) : (8.5, 11.0);
        double contentWidthIn = pageWidthIn - 1.5;
        double maxImageHeightIn = pageHeightIn - 1.5 - 1.6; // leave room for the step text and footer
        if (!string.IsNullOrWhiteSpace(options.Footer)) maxImageHeightIn -= 0.15;

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Colors.Gray;
        if (!string.IsNullOrWhiteSpace(options.Footer))
        {
            footer.AddText(options.Footer.Trim());
            footer.AddLineBreak();
        }
        footer.AddText(guide.Title + "  ·  Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        var title = section.AddParagraph(guide.Title);
        title.Format.Font.Size = 20;
        title.Format.Font.Bold = true;
        title.Format.SpaceAfter = Unit.FromPoint(4);

        string counts = guide.SectionCount > 1
            ? $"{guide.SectionCount} sections  ·  {guide.StepCount} steps"
            : $"{guide.StepCount} steps";
        var sub = section.AddParagraph($"{counts}  ·  {DateTime.Now:MMMM d, yyyy}");
        sub.Format.Font.Size = 9;
        sub.Format.Font.Color = Colors.Gray;
        sub.Format.SpaceAfter = Unit.FromPoint(12);

        var tip = new TipLook(new Color(0xFF, 0xF6, 0xDB), new Color(0xF2, 0xB7, 0x05), new Color(0x8A, 0x60, 0x00),
            Unit.Zero, Unit.FromInch(contentWidthIn), DropQuotes: false);

        foreach (var step in guide.Steps)
        {
            if (step.Kind == StepKind.Heading)
            {
                var p = section.AddParagraph();
                p.Format.Font.Bold = true;
                p.Format.KeepWithNext = true;
                if (step.IsSubsection)
                {
                    p.Format.Font.Size = 12.5;
                    p.Format.SpaceBefore = Unit.FromPoint(18);
                    p.Format.SpaceAfter = Unit.FromPoint(2);
                }
                else
                {
                    p.Format.Font.Size = 15;
                    p.Format.SpaceBefore = Unit.FromPoint(24);
                    p.Format.SpaceAfter = Unit.FromPoint(4);
                    p.Format.Borders.Bottom.Color = new Color(0xFF, 0x7A, 0x00);
                    p.Format.Borders.Bottom.Width = Unit.FromPoint(1.5);
                    p.Format.Borders.DistanceFromBottom = Unit.FromPoint(3);
                }
                AddText(p, step.Description, bold: false);
                continue;
            }
            if (step.IsTip)
            {
                PdfText.AddTip(section, step.Text, tip, spaceBefore: 10);
                PdfText.Gap(section, 4);
                continue;
            }
            int number = step.Number;
            PdfText.Add(section.Elements, step.Text, new PdfTextStyle
            {
                SpaceBefore = 14,
                SpaceAfter = 6,
                KeepWithNext = ExportCommon.HasImage(step),
                Lead = step.Kind == StepKind.Step ? p => p.AddFormattedText($"Step {number}.  ", TextFormat.Bold) : null
            });

            if (ExportCommon.HasImage(step))
            {
                var (pw, ph) = ExportCommon.PngSize(step.ImagePath!);
                double aspect = pw > 0 && ph > 0 ? ph / (double)pw : 9.0 / 16.0;
                // Screenshots are shown at most ~96 dpi so small dialogs aren't blown up, and never taller than a page.
                double widthIn = Math.Min(contentWidthIn, pw > 0 ? pw / 96.0 : contentWidthIn);
                if (widthIn * aspect > maxImageHeightIn) widthIn = maxImageHeightIn / aspect;

                var ip = section.AddParagraph();
                var img = ip.AddImage(step.ImagePath!);
                img.LockAspectRatio = true;
                img.Width = Unit.FromInch(widthIn);
                img.LineFormat.Color = Colors.LightGray;
                img.LineFormat.Width = Unit.FromPoint(0.5);
            }
        }

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(path);
    }

    /// <summary>Adds text, turning line breaks (from multi-line notes) into PDF line breaks.</summary>
    private static void AddText(Paragraph p, string text, bool bold)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) p.AddLineBreak();
            if (lines[i].Length == 0) continue;
            if (bold) p.AddFormattedText(lines[i], TextFormat.Bold);
            else p.AddText(lines[i]);
        }
    }
}
