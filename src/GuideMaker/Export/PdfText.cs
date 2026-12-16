using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>How <see cref="PdfText.Add"/> lays out a piece of formatted text.</summary>
internal sealed record PdfTextStyle
{
    /// <summary>Where the text starts, from the left edge of the page's text area (or of a table cell).</summary>
    public Unit Indent { get; init; } = Unit.Zero;

    /// <summary>Space before the first paragraph and after the last, in points.</summary>
    public double SpaceBefore { get; init; }
    public double SpaceAfter { get; init; }

    /// <summary>Space between the paragraphs and list items inside the text, in points.</summary>
    public double LineGap { get; init; } = 2;

    /// <summary>Keep the text on the same page as what comes next (its screenshot).</summary>
    public bool KeepWithNext { get; init; }

    /// <summary>Show quoted names ("Save") as bold without the quotes.</summary>
    public bool DropQuotes { get; init; }

    /// <summary>Adds something in front of the first paragraph, such as "Step 3." or a step number.</summary>
    public Action<Paragraph>? Lead { get; init; }

    /// <summary>
    /// When set, the lead hangs this far to the left of <see cref="Indent"/> (a numbered list), with the text lined
    /// up after it; otherwise the lead runs into the text.
    /// </summary>
    public Unit? LeadHang { get; init; }
}

/// <summary>A screenshot in a PDF: the file, how wide to show it, and the colour and width (points) of its border.</summary>
internal sealed record PdfPicture(string Path, double WidthIn, Color Line, double LineWidth);

/// <summary>Colours and size of a tip box.</summary>
internal sealed record TipLook(Color Fill, Color? Border, Color Icon, Unit Indent, Unit Width, bool DropQuotes);

/// <summary>Formatted text (bold, italic, underline, lists) and tip boxes in a MigraDoc PDF.</summary>
internal static class PdfText
{
    /// <summary>How far each level of a list is indented, and how far its bullet or number hangs out.</summary>
    public static readonly Unit ListIndent = Unit.FromInch(0.25);

    public const string LightbulbGlyph = "";

    public static void Add(DocumentElements into, IReadOnlyList<Block> blocks, PdfTextStyle style)
    {
        var list = RichText.Renumber(blocks);
        var lead = style.Lead;
        if (lead is not null && (list.Count == 0 || list[0].IsListItem))
        {
            // The text starts with a list: the lead goes on a line of its own.
            var lp = NewParagraph(into, style, first: true, last: list.Count == 0);
            lp.Format.LeftIndent = style.Indent;
            if (style.LeadHang is { } hang) Hang(lp, style.Indent, hang);
            lead(lp);
            lead = null;
            style = style with { SpaceBefore = style.LineGap };
        }
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            var p = NewParagraph(into, style, first: i == 0, last: i == list.Count - 1);
            if (b.IsListItem)
            {
                Unit left = style.Indent + ListIndent * (b.Level + 1);
                Hang(p, left, ListIndent);
                p.AddText(b.Kind == BlockKind.Number ? b.Number + "." : b.Level == 0 ? "•" : "–");
                p.AddTab();
            }
            else
            {
                p.Format.LeftIndent = style.Indent;
                if (i == 0 && lead is not null && style.LeadHang is { } hang) Hang(p, style.Indent, hang);
            }
            if (i == 0 && lead is not null) lead(p);
            AddSpans(p, b, style.DropQuotes);
        }
    }

    private static Paragraph NewParagraph(DocumentElements into, PdfTextStyle style, bool first, bool last)
    {
        var p = into.AddParagraph();
        p.Format.SpaceBefore = Unit.FromPoint(first ? style.SpaceBefore : 0);
        p.Format.SpaceAfter = Unit.FromPoint(last ? style.SpaceAfter : style.LineGap);
        p.Format.KeepWithNext = !last || style.KeepWithNext;
        return p;
    }

    /// <summary>Text lined up at <paramref name="left"/>, with the first thing on the line hanging out by <paramref name="hang"/>.</summary>
    private static void Hang(Paragraph p, Unit left, Unit hang)
    {
        p.Format.LeftIndent = left;
        p.Format.FirstLineIndent = -hang;
        p.Format.TabStops.ClearAll();
        p.Format.TabStops.AddTabStop(left);
    }

    public static void AddSpans(Paragraph p, Block block, bool dropQuotes)
    {
        foreach (var span in ExportCommon.Emphasize(block, dropQuotes))
        {
            var t = p.AddFormattedText(span.Text);
            if (span.Bold) t.Bold = true;
            if (span.Italic) t.Italic = true;
            if (span.Underline) t.Underline = Underline.Single;
        }
    }

    /// <summary>Adds an icon from Windows' icon font; false if the font isn't there.</summary>
    public static bool AddIcon(Paragraph p, string glyph, Color color, double size)
    {
        if (!WindowsFontResolver.HasIconFont) return false;
        var t = p.AddFormattedText(glyph);
        t.Font.Name = WindowsFontResolver.IconFont;
        t.Font.Size = size;
        t.Font.Color = color;
        t.Bold = false;
        t.Italic = false;
        return true;
    }

    /// <summary>A shaded box with a lightbulb and the tip's text.</summary>
    public static void AddPicture(Paragraph p, PdfPicture picture)
    {
        var img = p.AddImage(picture.Path);
        img.LockAspectRatio = true;
        img.Width = Unit.FromInch(picture.WidthIn);
        img.LineFormat.Color = picture.Line;
        img.LineFormat.Width = Unit.FromPoint(picture.LineWidth);
    }

    /// <summary>
    /// Text with a screenshot beside it, on the left or the right: a table row <paramref name="widthIn"/> wide,
    /// starting <paramref name="indent"/> from the left. (A row can't break across pages, so keep the text short.)
    /// </summary>
    public static void AddBeside(Section section, double widthIn, PdfPicture picture, bool pictureLeft, Action<DocumentElements> addText,
        Unit? indent = null, double gapIn = 0.25)
    {
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.LeftPadding = table.RightPadding = table.TopPadding = table.BottomPadding = Unit.Zero;
        var left = indent ?? Unit.Zero;
        table.Rows.LeftIndent = left;
        var pictureWidth = Unit.FromInch(picture.WidthIn + gapIn);
        var textWidth = Unit.FromInch(widthIn) - left - pictureWidth;
        table.AddColumn(pictureLeft ? pictureWidth : textWidth);
        table.AddColumn(pictureLeft ? textWidth : pictureWidth);
        var row = table.AddRow();
        row.VerticalAlignment = VerticalAlignment.Top;
        var ip = row.Cells[pictureLeft ? 0 : 1].AddParagraph();
        ip.Format.Alignment = pictureLeft ? ParagraphAlignment.Left : ParagraphAlignment.Right;
        ip.Format.SpaceBefore = Unit.FromPoint(2);
        AddPicture(ip, picture);
        addText(row.Cells[pictureLeft ? 1 : 0].Elements);
    }

    /// <summary>
    /// A tip: a shaded box with a lightbulb, the text, and any screenshot, under the text or beside it
    /// (<paramref name="side"/>). A screenshot under the text is made narrower if it doesn't fit in the box.
    /// </summary>
    public static void AddTip(Section section, IReadOnlyList<Block> blocks, TipLook look, double spaceBefore,
        PdfPicture? picture = null, ImageSide side = ImageSide.Auto)
    {
        Gap(section, spaceBefore);
        var table = section.AddTable();
        table.Borders.Visible = false;
        table.Rows.LeftIndent = look.Indent;
        table.TopPadding = table.BottomPadding = Unit.FromPoint(7);
        table.LeftPadding = Unit.FromPoint(8);
        table.RightPadding = Unit.FromPoint(10);
        var padding = Unit.FromPoint(18);
        var iconWidth = Unit.FromInch(0.4);
        bool beside = picture is not null && side is ImageSide.Left or ImageSide.Right;
        var pictureWidth = beside ? Unit.FromInch(picture!.WidthIn + 0.12) + padding : Unit.Zero;
        var textWidth = look.Width - iconWidth - pictureWidth;
        table.AddColumn(iconWidth);
        if (beside && side == ImageSide.Left) table.AddColumn(pictureWidth);
        table.AddColumn(textWidth);
        if (beside && side == ImageSide.Right) table.AddColumn(pictureWidth);
        var row = table.AddRow();
        row.Shading.Color = look.Fill;
        row.VerticalAlignment = VerticalAlignment.Top;
        if (look.Border is { } border)
        {
            row.Cells[0].Borders.Left.Color = border;
            row.Cells[0].Borders.Left.Width = Unit.FromPoint(3);
        }
        var ip = row.Cells[0].AddParagraph();
        ip.Format.SpaceBefore = Unit.FromPoint(1);
        if (!AddIcon(ip, LightbulbGlyph, look.Icon, 15))
        {
            var t = ip.AddFormattedText("Tip", TextFormat.Bold);
            t.Font.Color = look.Icon;
            t.Font.Size = 9;
        }
        int textCell = beside && side == ImageSide.Left ? 2 : 1;
        Add(row.Cells[textCell].Elements, blocks, new PdfTextStyle { DropQuotes = look.DropQuotes });
        if (picture is null) return;
        if (beside)
        {
            var bp = row.Cells[side == ImageSide.Left ? 1 : 2].AddParagraph();
            bp.Format.SpaceBefore = Unit.FromPoint(2);
            bp.Format.Alignment = side == ImageSide.Left ? ParagraphAlignment.Left : ParagraphAlignment.Right;
            AddPicture(bp, picture);
        }
        else
        {
            var pp = row.Cells[1].AddParagraph();
            pp.Format.SpaceBefore = Unit.FromPoint(6);
            AddPicture(pp, picture with { WidthIn = Math.Min(picture.WidthIn, (textWidth - padding).Inch) });
        }
    }

    /// <summary>Empty space of the given height, in points (tables have no space before of their own).</summary>
    public static void Gap(Section section, double points)
    {
        if (points <= 0) return;
        var p = section.AddParagraph();
        p.Format.LineSpacingRule = LineSpacingRule.Exactly;
        p.Format.LineSpacing = Unit.FromPoint(points);
        p.Format.Font.Size = 1;
        p.Format.KeepWithNext = true;
    }

    /// <summary>A colour from #RRGGBB, or the fallback.</summary>
    public static Color ParseColor(string? hex, Color fallback)
    {
        string? t = Settings.AppSettings.NormalizeColor(hex);
        if (t is null) return fallback;
        uint v = Convert.ToUInt32(t[1..], 16);
        return new Color((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    /// <summary><paramref name="c"/> mixed with white: 0 is white, 1 is the colour.</summary>
    public static Color Tint(Color c, double amount) => new(
        (byte)Math.Round(255 - (255 - c.R) * amount),
        (byte)Math.Round(255 - (255 - c.G) * amount),
        (byte)Math.Round(255 - (255 - c.B) * amount));

    /// <summary><paramref name="c"/> mixed with black: 0 is the colour, 1 is black.</summary>
    public static Color Shade(Color c, double amount) => new(
        (byte)Math.Round(c.R * (1 - amount)), (byte)Math.Round(c.G * (1 - amount)), (byte)Math.Round(c.B * (1 - amount)));

    /// <summary>True for light colours, where white text would be hard to read.</summary>
    public static bool IsLight(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255 > 0.62;
}
