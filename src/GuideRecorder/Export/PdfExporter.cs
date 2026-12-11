using MigraDoc.DocumentObjectModel;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace GuideRecorder.Export;

/// <summary>Renders a guide to PDF with MigraDoc (PDFsharp, MIT licensed).</summary>
public static class PdfExporter
{
    static PdfExporter()
    {
        // Let PDFsharp use the fonts installed in Windows (Segoe UI, Arial, ...).
        GlobalFontSettings.FontResolver ??= new WindowsFontResolver();
    }

    public static void Save(ExportGuide guide, string path)
    {
        var doc = new Document();
        doc.Info.Title = guide.Title;
        doc.Info.Author = Environment.UserName;

        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = "Segoe UI";
        normal.Font.Size = 11;

        var section = doc.AddSection();
        var ps = section.PageSetup;
        ps.PageFormat = PageFormat.Letter;
        ps.TopMargin = ps.BottomMargin = Unit.FromInch(0.75);
        ps.LeftMargin = ps.RightMargin = Unit.FromInch(0.75);

        double contentWidthIn = 8.5 - 1.5;
        double maxImageHeightIn = 11 - 1.5 - 1.6; // leave room for the step text and footer

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = 8;
        footer.Format.Font.Color = Colors.Gray;
        footer.AddText(guide.Title + "  ·  Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();

        var title = section.AddParagraph(guide.Title);
        title.Format.Font.Size = 20;
        title.Format.Font.Bold = true;
        title.Format.SpaceAfter = Unit.FromPoint(4);

        var sub = section.AddParagraph($"{guide.Steps.Count} steps  ·  {DateTime.Now:MMMM d, yyyy}");
        sub.Format.Font.Size = 9;
        sub.Format.Font.Color = Colors.Gray;
        sub.Format.SpaceAfter = Unit.FromPoint(12);

        foreach (var step in guide.Steps)
        {
            var p = section.AddParagraph();
            p.Format.SpaceBefore = Unit.FromPoint(14);
            p.Format.SpaceAfter = Unit.FromPoint(6);
            p.Format.KeepWithNext = true;
            p.AddFormattedText($"Step {step.Number}.  ", TextFormat.Bold);
            foreach (var run in ExportCommon.Runs(step.Description))
            {
                if (run.Bold) p.AddFormattedText(run.Text, TextFormat.Bold);
                else p.AddText(run.Text);
            }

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
}
