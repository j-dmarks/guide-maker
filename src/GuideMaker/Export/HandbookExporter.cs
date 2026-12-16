using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>Settings for a PDF handbook.</summary>
/// <param name="A4">A4 paper instead of US Letter.</param>
/// <param name="Footer">Extra footer line on every page, such as a company name and support number.</param>
/// <param name="Color">The title band and tip colour, as #RRGGBB.</param>
/// <param name="LogoPath">A picture for the bottom of the contents page, or null.</param>
public sealed record HandbookOptions(bool A4 = false, string? Footer = null, string? Color = null, string? LogoPath = null);

/// <summary>
/// A guide as a handbook: a coloured title band on every page, a contents page (when there are two or more
/// headings) with dotted lines to page numbers, compact numbered steps, small screenshots beside their step, and
/// tips in shaded boxes. Headings are also PDF bookmarks.
/// </summary>
public static class HandbookExporter
{
    static HandbookExporter()
    {
        GlobalFontSettings.FontResolver ??= new WindowsFontResolver();
    }

    private const string Font = "Segoe UI";
    private static readonly Color TextColor = new(0x1F, 0x1F, 0x1F);
    private static readonly Color Muted = new(0x6B, 0x6B, 0x6B);

    /// <summary>Where a step's text starts; its number hangs to the left of it.</summary>
    private static readonly Unit StepIndent = Unit.FromInch(0.55);
    private static readonly Unit NumberHang = Unit.FromInch(0.27);

    /// <summary>
    /// Unless a position was chosen for it, a step's screenshot up to this wide (at 96 dpi) goes beside its text,
    /// shown at most <see cref="BesideWidthIn"/> wide; taller ones go below (a row beside the text can't break
    /// across pages). A screenshot put on the left or right is shown at most <see cref="BesideWidthIn"/> wide.
    /// </summary>
    private const double BesideMaxWidthIn = 3.4;
    private const double BesideWidthIn = 3.1;
    private const double BesideMaxHeightIn = 6.0;
    private const int BesideMaxTextLength = 700;

    public static void Save(ExportGuide guide, string path, HandbookOptions options)
    {
        var brand = PdfText.ParseColor(options.Color, PdfText.ParseColor(Settings.AppSettings.DefaultHandbookColor, Colors.DarkOrange));
        var (pageWidthIn, pageHeightIn) = options.A4 ? (8.27, 11.69) : (8.5, 11.0);
        const double sideMarginIn = 0.6;
        double contentWidthIn = pageWidthIn - 2 * sideMarginIn;
        string title = string.IsNullOrWhiteSpace(guide.Title) ? "Guide" : guide.Title.Trim();

        var doc = new Document();
        doc.Info.Title = title;
        doc.Info.Author = Environment.UserName;
        var normal = doc.Styles[StyleNames.Normal]!;
        normal.Font.Name = Font;
        normal.Font.Size = 11;
        normal.Font.Color = TextColor;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.05;

        // Bookmarks by position: two headings can have the same text.
        var headings = guide.Steps.Select((s, i) => (Step: s, Bookmark: Bookmark(i))).Where(x => x.Step.Kind == StepKind.Heading).ToList();

        // ---------------- Contents page ----------------
        if (headings.Count >= 2)
        {
            var contents = doc.AddSection();
            double logoHeightIn = 0;
            string? logo = options.LogoPath is { } lp && System.IO.File.Exists(lp) ? lp : null;
            (double W, double H) logoSize = default;
            if (logo is not null)
            {
                logoSize = LogoSize(logo, maxWidthIn: 2.4, maxHeightIn: 0.8);
                logoHeightIn = logoSize.H;
            }
            SetUpPage(contents, options, sideMarginIn, bandHeightIn: 0.92,
                bottomMarginIn: 0.8 + (logo is null ? 0 : logoHeightIn + 0.25) + (string.IsNullOrWhiteSpace(options.Footer) ? 0 : 0.18));
            AddBand(contents, title, brand, pageWidthIn, bandHeightIn: 0.92, fontSize: 22);
            AddFooter(contents, options, logo is null ? null : (logo, logoSize));
            AddContents(contents, headings, contentWidthIn);
        }

        // ---------------- The guide ----------------
        var body = doc.AddSection();
        SetUpPage(body, options, sideMarginIn, bandHeightIn: 0.64,
            bottomMarginIn: 0.8 + (string.IsNullOrWhiteSpace(options.Footer) ? 0 : 0.18));
        AddBand(body, title, brand, pageWidthIn, bandHeightIn: 0.64, fontSize: 18);
        AddFooter(body, options, null);

        double maxImageHeightIn = pageHeightIn - 1.6 - 0.8 - 1.0; // room for the band, footer and the step's text
        var tip = new TipLook(PdfText.Tint(brand, 0.16), null, PdfText.IsLight(brand) ? PdfText.Shade(brand, 0.55) : PdfText.Shade(brand, 0.1),
            Unit.FromInch(0.3), Unit.FromInch(Math.Min(contentWidthIn - 0.6, 5.6)), DropQuotes: true);

        bool first = true;
        StepKind? previous = null;
        for (int index = 0; index < guide.Steps.Count; index++)
        {
            var step = guide.Steps[index];
            switch (step.Kind)
            {
                case StepKind.Heading:
                {
                    var p = body.AddParagraph();
                    p.Format.Font.Bold = true;
                    p.Format.KeepWithNext = true;
                    p.Format.Font.Size = step.IsSubsection ? 12.5 : 15.5;
                    p.Format.SpaceBefore = Unit.FromPoint(first ? 0 : step.IsSubsection ? 14 : 22);
                    p.Format.SpaceAfter = Unit.FromPoint(step.IsSubsection ? 4 : 7);
                    p.Format.OutlineLevel = step.IsSubsection ? OutlineLevel.Level2 : OutlineLevel.Level1;
                    p.AddBookmark(Bookmark(index));
                    p.AddText(OneLine(step.Description));
                    break;
                }
                case StepKind.Note when step.IsTip:
                {
                    bool beside = ExportCommon.PdfBeside(step);
                    var picture = ExportCommon.HasImage(step)
                        ? Picture(step.ImagePath!, beside ? BesideWidthIn - 0.5 : contentWidthIn, maxImageHeightIn) : null;
                    // A tip is narrower than the page, unless a picture beside its text needs the room.
                    var look = beside && picture is not null ? tip with { Width = Unit.FromInch(contentWidthIn - 0.6) } : tip;
                    PdfText.AddTip(body, step.Text, look, spaceBefore: first ? 0 : 8, picture, beside ? step.Side : ImageSide.Below);
                    PdfText.Gap(body, 4);
                    break;
                }
                case StepKind.Note:
                    AddNote(body, step, contentWidthIn, maxImageHeightIn, spaceBefore: first || previous == StepKind.Heading ? 0 : 8);
                    break;
                default:
                    AddStep(body, step, contentWidthIn, maxImageHeightIn, previous);
                    break;
            }
            first = false;
            previous = step.Kind;
        }

        var renderer = new PdfDocumentRenderer { Document = doc };
        renderer.RenderDocument();
        renderer.PdfDocument.PageMode = PdfSharp.Pdf.PdfPageMode.UseOutlines;
        renderer.PdfDocument.Save(path);
    }

    /// <summary>
    /// The contents: one row per heading, with dots out to its page number. A table, so long headings wrap
    /// before the page numbers, which line up in a column on the right.
    /// </summary>
    private static void AddContents(Section contents, List<(ExportStep Step, string Bookmark)> headings, double contentWidthIn)
    {
        var numberWidth = Unit.FromInch(0.45);
        var textWidth = Unit.FromInch(contentWidthIn) - numberWidth;
        var table = contents.AddTable();
        table.Borders.Visible = false;
        table.LeftPadding = table.RightPadding = table.TopPadding = table.BottomPadding = Unit.Zero;
        table.AddColumn(textWidth);
        table.AddColumn(numberWidth);
        foreach (var (step, bookmark) in headings)
        {
            var row = table.AddRow();
            row.VerticalAlignment = VerticalAlignment.Bottom;
            row.TopPadding = Unit.FromPoint(step.IsSubsection ? 1.5 : 5);

            var p = row.Cells[0].AddParagraph();
            p.Format.TabStops.AddTabStop(textWidth, TabAlignment.Right, TabLeader.Dots);
            if (step.IsSubsection) p.Format.LeftIndent = Unit.FromInch(0.22);
            else p.Format.Font.Bold = true;
            var link = p.AddHyperlink(bookmark);
            link.AddText(OneLine(step.Description) + " ");
            link.AddTab();

            var n = row.Cells[1].AddParagraph();
            n.Format.Alignment = ParagraphAlignment.Right;
            if (!step.IsSubsection) n.Format.Font.Bold = true;
            n.AddHyperlink(bookmark).AddPageRefField(bookmark);
        }
    }

    private static void AddStep(Section body, ExportStep step, double contentWidthIn, double maxImageHeightIn, StepKind? previous)
    {
        int number = step.Number;
        double spaceBefore = previous is null or StepKind.Heading ? 2 : previous == StepKind.Step ? 6 : 8;
        var textStyle = new PdfTextStyle
        {
            Indent = StepIndent,
            LeadHang = NumberHang,
            Lead = p => { p.AddText(number + "."); p.AddTab(); },
            LineGap = 3,
            DropQuotes = true,
        };

        if (!ExportCommon.HasImage(step))
        {
            PdfText.Add(body.Elements, step.Text, textStyle with { SpaceBefore = spaceBefore, SpaceAfter = 2 });
            return;
        }

        var (pw, ph) = ExportCommon.PngSize(step.ImagePath!);
        double aspect = pw > 0 && ph > 0 ? ph / (double)pw : 9.0 / 16.0;
        double naturalWidthIn = pw > 0 ? pw / 96.0 : contentWidthIn;
        double besideWidthIn = Math.Min(naturalWidthIn, BesideWidthIn);
        bool beside = step.Side switch
        {
            ImageSide.Left or ImageSide.Right => ExportCommon.PdfBeside(step),
            ImageSide.Below => false,
            _ => naturalWidthIn <= BesideMaxWidthIn && besideWidthIn * aspect <= BesideMaxHeightIn &&
                 step.Description.Length <= BesideMaxTextLength,
        };

        if (beside && step.Side == ImageSide.Left)
        {
            // The number at the margin as usual, then the screenshot, then the text.
            PdfText.Gap(body, spaceBefore);
            var picture = Picture(step.ImagePath!, BesideWidthIn, Math.Min(BesideMaxHeightIn, maxImageHeightIn));
            const double leftGapIn = 0.25;
            var table = body.AddTable();
            table.Borders.Visible = false;
            table.LeftPadding = table.RightPadding = table.TopPadding = Unit.Zero;
            table.BottomPadding = Unit.FromPoint(6);
            table.AddColumn(StepIndent);
            table.AddColumn(Unit.FromInch(picture.WidthIn + leftGapIn));
            table.AddColumn(Unit.FromInch(contentWidthIn - picture.WidthIn - leftGapIn) - StepIndent);
            var row = table.AddRow();
            row.VerticalAlignment = VerticalAlignment.Top;
            var np = row.Cells[0].AddParagraph();
            np.Format.LeftIndent = StepIndent - NumberHang;
            np.AddText(number + ".");
            var lp = row.Cells[1].AddParagraph();
            lp.Format.SpaceBefore = Unit.FromPoint(2);
            PdfText.AddPicture(lp, picture);
            PdfText.Add(row.Cells[2].Elements, step.Text, textStyle with { Indent = Unit.Zero, LeadHang = null, Lead = null });
            return;
        }

        if (beside)
        {
            besideWidthIn = Picture(step.ImagePath!, BesideWidthIn, Math.Min(BesideMaxHeightIn, maxImageHeightIn)).WidthIn;
            // Text on the left, the screenshot on the right, as in a printed handbook.
            PdfText.Gap(body, spaceBefore);
            const double gapIn = 0.25;
            var table = body.AddTable();
            table.Borders.Visible = false;
            table.LeftPadding = table.RightPadding = table.TopPadding = Unit.Zero;
            table.BottomPadding = Unit.FromPoint(6);
            table.AddColumn(Unit.FromInch(contentWidthIn - besideWidthIn - gapIn));
            table.AddColumn(Unit.FromInch(besideWidthIn + gapIn));
            var row = table.AddRow();
            row.VerticalAlignment = VerticalAlignment.Top;
            PdfText.Add(row.Cells[0].Elements, step.Text, textStyle);
            var ip = row.Cells[1].AddParagraph();
            ip.Format.Alignment = ParagraphAlignment.Right;
            ip.Format.SpaceBefore = Unit.FromPoint(2);
            AddImage(ip, step.ImagePath!, besideWidthIn);
            return;
        }

        PdfText.Add(body.Elements, step.Text, textStyle with { SpaceBefore = spaceBefore, SpaceAfter = 6, KeepWithNext = true });
        double widthIn = Math.Min(contentWidthIn - StepIndent.Inch, naturalWidthIn);
        if (widthIn * aspect > maxImageHeightIn) widthIn = maxImageHeightIn / aspect;
        var para = body.AddParagraph();
        para.Format.LeftIndent = StepIndent;
        para.Format.Alignment = ParagraphAlignment.Center;
        para.Format.SpaceAfter = Unit.FromPoint(8);
        AddImage(para, step.ImagePath!, widthIn);
    }

    /// <summary>Text (not a tip) and its screenshot: under the text, or beside it if it was put on the left or right.</summary>
    private static void AddNote(Section body, ExportStep step, double contentWidthIn, double maxImageHeightIn, double spaceBefore)
    {
        var style = new PdfTextStyle { SpaceBefore = spaceBefore, SpaceAfter = 4, LineGap = 3, DropQuotes = true };
        if (!ExportCommon.HasImage(step))
        {
            PdfText.Add(body.Elements, step.Text, style);
            return;
        }
        if (ExportCommon.PdfBeside(step))
        {
            PdfText.Gap(body, spaceBefore);
            PdfText.AddBeside(body, contentWidthIn, Picture(step.ImagePath!, BesideWidthIn, Math.Min(BesideMaxHeightIn, maxImageHeightIn)),
                step.Side == ImageSide.Left, into => PdfText.Add(into, step.Text, style with { SpaceBefore = 0, SpaceAfter = 0 }));
            PdfText.Gap(body, 8);
            return;
        }
        PdfText.Add(body.Elements, step.Text, style with { SpaceAfter = 6, KeepWithNext = true });
        var para = body.AddParagraph();
        para.Format.Alignment = ParagraphAlignment.Center;
        para.Format.SpaceAfter = Unit.FromPoint(8);
        PdfText.AddPicture(para, Picture(step.ImagePath!, contentWidthIn, maxImageHeightIn));
    }

    private static PdfPicture Picture(string file, double maxWidthIn, double maxHeightIn) =>
        new(file, ExportCommon.PdfWidthIn(file, maxWidthIn, maxHeightIn), new Color(0xC8, 0xC8, 0xC8), 0.75);

    private static void AddImage(Paragraph p, string file, double widthIn)
    {
        var img = p.AddImage(file);
        img.LockAspectRatio = true;
        img.Width = Unit.FromInch(widthIn);
        img.LineFormat.Color = new Color(0xC8, 0xC8, 0xC8);
        img.LineFormat.Width = Unit.FromPoint(0.75);
    }

    private static void SetUpPage(Section section, HandbookOptions options, double sideMarginIn, double bandHeightIn, double bottomMarginIn)
    {
        var ps = section.PageSetup;
        ps.PageFormat = options.A4 ? PageFormat.A4 : PageFormat.Letter;
        ps.LeftMargin = ps.RightMargin = Unit.FromInch(sideMarginIn);
        ps.TopMargin = Unit.FromInch(bandHeightIn + 0.36);
        ps.HeaderDistance = Unit.Zero;
        ps.BottomMargin = Unit.FromInch(bottomMarginIn);
        ps.FooterDistance = Unit.FromInch(0.4);
    }

    /// <summary>The coloured band across the top of every page, with the title in it.</summary>
    private static void AddBand(Section section, string title, Color brand, double pageWidthIn, double bandHeightIn, double fontSize)
    {
        if (title.Length > 80) fontSize -= 5;
        else if (title.Length > 50) fontSize -= 3;
        var frame = section.Headers.Primary.AddTextFrame();
        frame.RelativeHorizontal = RelativeHorizontal.Page;
        frame.RelativeVertical = RelativeVertical.Page;
        frame.Left = ShapePosition.Left;
        frame.Top = ShapePosition.Top;
        frame.Width = Unit.FromInch(pageWidthIn);
        frame.Height = Unit.FromInch(bandHeightIn);
        frame.WrapFormat.Style = WrapStyle.Through;
        frame.FillFormat.Color = brand;
        frame.LineFormat.Visible = false;
        double lineIn = fontSize * 1.36 / 72;
        frame.MarginTop = Unit.FromInch(Math.Max(0.04, (bandHeightIn - lineIn) / 2));
        frame.MarginLeft = frame.MarginRight = Unit.FromInch(0.5);
        var p = frame.AddParagraph(OneLine(title));
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.Font.Size = fontSize;
        p.Format.Font.Bold = true;
        p.Format.Font.Color = PdfText.IsLight(brand) ? TextColor : Colors.White;
        p.Format.LineSpacingRule = LineSpacingRule.Single;
    }

    /// <summary>Footer: the logo (contents page only), the footer text from Settings, and the page number.</summary>
    private static Paragraph AddFooter(Section section, HandbookOptions options, (string File, (double W, double H) Size)? logo)
    {
        var footer = section.Footers.Primary;
        if (logo is { } l)
        {
            var lp = footer.AddParagraph();
            lp.Format.Alignment = ParagraphAlignment.Center;
            lp.Format.SpaceAfter = Unit.FromPoint(10);
            var img = lp.AddImage(l.File);
            img.LockAspectRatio = true;
            img.Width = Unit.FromInch(l.Size.W);
        }
        if (!string.IsNullOrWhiteSpace(options.Footer))
        {
            var fp = footer.AddParagraph(options.Footer.Trim());
            fp.Format.Alignment = ParagraphAlignment.Center;
            fp.Format.Font.Size = 8;
            fp.Format.Font.Color = Muted;
            fp.Format.SpaceAfter = Unit.FromPoint(2);
        }
        var p = footer.AddParagraph();
        p.Format.Alignment = ParagraphAlignment.Center;
        p.Format.Font.Size = 10;
        p.AddPageField();
        return p;
    }

    /// <summary>The logo's size in inches, fitted inside the box and never enlarged past 150 dpi.</summary>
    private static (double W, double H) LogoSize(string file, double maxWidthIn, double maxHeightIn)
    {
        var (w, h) = ImageSize(file);
        if (w <= 0 || h <= 0) return (maxWidthIn, maxHeightIn);
        double widthIn = Math.Min(maxWidthIn, w / 150.0);
        double heightIn = widthIn * h / w;
        if (heightIn > maxHeightIn) { heightIn = maxHeightIn; widthIn = heightIn * w / h; }
        return (widthIn, heightIn);
    }

    private static (int W, int H) ImageSize(string file)
    {
        try
        {
            using var stream = System.IO.File.OpenRead(file);
            var frame = System.Windows.Media.Imaging.BitmapFrame.Create(stream, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                System.Windows.Media.Imaging.BitmapCacheOption.None);
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static string Bookmark(int index) => $"h{index}";

    private static string OneLine(string text) => string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
}
