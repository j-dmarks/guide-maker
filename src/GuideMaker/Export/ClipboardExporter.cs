using System.IO;
using System.Text;
using System.Windows;
using GuideMaker.Models;

namespace GuideMaker.Export;

/// <summary>
/// Puts the whole guide on the clipboard as HTML + RTF + plain text, so it can be pasted
/// straight into an Outlook/Gmail message, Word, OneNote, a ticketing system, etc.
/// </summary>
public static class ClipboardExporter
{
    public static void Copy(ExportGuide guide, ImageEmbedding embedding)
    {
        var data = new DataObject();
        data.SetData(DataFormats.Html, ToCfHtml(HtmlExporter.BuildFragment(guide, embedding)));
        data.SetData(DataFormats.Rtf, BuildRtf(guide));
        data.SetData(DataFormats.UnicodeText, BuildText(guide));
        Clipboard.SetDataObject(data, copy: true);
    }

    public static string BuildText(ExportGuide guide)
    {
        var sb = new StringBuilder();
        sb.AppendLine(guide.Title).AppendLine();
        foreach (var s in guide.Steps)
        {
            switch (s.Kind)
            {
                case StepKind.Heading when s.IsSubsection:
                    sb.AppendLine().AppendLine(s.Description);
                    break;
                case StepKind.Heading:
                    sb.AppendLine().AppendLine(s.Description).AppendLine(new string('-', Math.Min(60, Math.Max(3, s.Description.Length))));
                    break;
                case StepKind.Note:
                    sb.AppendLine(Lines((s.IsTip ? "Tip: " : "") + RichText.Plain(s.Text)));
                    break;
                default:
                    sb.AppendLine(Lines($"Step {s.Number}. {RichText.Plain(s.Text)}"));
                    break;
            }
        }
        return sb.ToString();
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

    /// <summary>Wraps an (ASCII-only) HTML fragment in the CF_HTML clipboard header.</summary>
    private static string ToCfHtml(string fragment)
    {
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string pre = "<html><body>\r\n<!--StartFragment-->";
        const string post = "<!--EndFragment-->\r\n</body></html>";
        int headerLen = string.Format(header, 0, 0, 0, 0).Length;
        int startHtml = headerLen;
        int startFrag = startHtml + pre.Length;
        int endFrag = startFrag + fragment.Length;
        int endHtml = endFrag + post.Length;
        return string.Format(header, startHtml, endHtml, startFrag, endFrag) + pre + fragment + post;
    }

    /// <summary>RTF with embedded PNGs; used by apps that prefer RTF (and as a fallback when HTML images can't load).</summary>
    public static string BuildRtf(ExportGuide guide)
    {
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Segoe UI;}}");
        sb.Append(@"{\colortbl;\red255\green246\blue219;\red242\green183\blue5;}\f0\fs22 "); // 1: tip shading, 2: tip border
        sb.Append(@"{\pard\sa200\b\fs36 ").Append(Esc(guide.Title)).Append(@"\par}");

        foreach (var step in guide.Steps)
        {
            if (step.Kind == StepKind.Heading)
            {
                sb.Append(step.IsSubsection ? @"{\pard\sb300\sa80\keepn\b\fs24 " : @"{\pard\sb400\sa120\keepn\b\fs28 ")
                  .Append(Esc(step.Description)).Append(@"\par}");
                continue;
            }
            bool tip = step.Kind == StepKind.Note && step.IsTip;
            string? lead = tip ? @"\b " + Esc("\U0001F4A1") + @" Tip:\b0  "
                : step.Kind == StepKind.Step ? @"\b Step " + step.Number + @".\b0  " : null;
            int spaceBefore = step.Kind == StepKind.Step ? 240 : 200;
            bool hasImage = ExportCommon.HasImage(step);

            if (step.IsBeside)
            {
                AppendRtfBeside(sb, step, lead, spaceBefore, tip);
                continue;
            }
            string style = tip ? @"\cfpat1\cbpat1\shading10000\brdrl\brdrs\brdrw40\brdrcf2\brsp120 " : "";
            AppendRtfText(sb, step.Text, lead, spaceBefore, style, keepWithImage: hasImage);
            if (hasImage)
            {
                // A tip's screenshot is shaded too, so it's inside the tip's box.
                sb.Append(@"{\pard\sa120 ").Append(style);
                AppendPicture(sb, step.ImagePath!, ExportCommon.MaxImageWidth - (tip ? 32 : 0));
                sb.Append(@"\par}");
            }
        }
        sb.Append('}');
        return sb.ToString();
    }

    private static void AppendPicture(StringBuilder sb, string path, int maxWidth)
    {
        var (pw, ph) = ExportCommon.PngSize(path);
        var (dw, dh) = ExportCommon.FitWidth(path, maxWidth);
        sb.Append(@"{\pict\pngblip")
          .Append(@"\picw").Append(pw).Append(@"\pich").Append(ph)
          .Append(@"\picwgoal").Append(dw * 15).Append(@"\pichgoal").Append(dh * 15).Append(' ');
        AppendHex(sb, File.ReadAllBytes(path));
        sb.Append('}');
    }

    /// <summary>The screenshot beside the text: a table row with a cell for each (a tip's cells are shaded).</summary>
    private static void AppendRtfBeside(StringBuilder sb, ExportStep step, string? lead, int spaceBefore, bool tip)
    {
        const int twips = 15; // per pixel at 96 dpi
        var (w, _) = ExportCommon.FitWidth(step.ImagePath!, ExportCommon.BesideImageWidth);
        int total = ExportCommon.MaxImageWidth * twips, pictureCell = (w + 16) * twips;
        bool left = step.Side == ImageSide.Left;

        // The space above, as a tiny empty paragraph with space before it (space before a table row would go inside its cells).
        sb.Append(@"{\pard\sb").Append(spaceBefore - 20).Append(@"\sa0\fs2\par}");
        sb.Append(@"{\trowd\trgaph0\trleft0\trkeep ");
        string cell = @"\clvertalt" + (tip ? @"\clcbpat1" : "");
        string firstCell = cell + (tip ? @"\clbrdrl\brdrs\brdrw40\brdrcf2\clpadl120\clpadfl3\clpadt100\clpadft3\clpadb100\clpadfb3" : "");
        string lastCell = cell + (tip ? @"\clpadr120\clpadfr3\clpadt100\clpadft3\clpadb100\clpadfb3" : "");
        int split = left ? pictureCell : total - pictureCell;
        sb.Append(firstCell).Append(@"\cellx").Append(split).Append(lastCell).Append(@"\cellx").Append(total).Append(' ');

        void Picture()
        {
            sb.Append(@"{\pard\intbl").Append(left ? @"\ri240" : @"\li240").Append(' ');
            AppendPicture(sb, step.ImagePath!, ExportCommon.BesideImageWidth);
            sb.Append(@"\cell}");
        }
        if (left) Picture();
        AppendRtfText(sb, step.Text, lead, 0, "", keepWithImage: false, inTable: true);
        if (!left) Picture();
        sb.Append(@"\row}");
    }

    /// <summary>
    /// Formatted text as RTF paragraphs; list items are indented with a bullet or number in front.
    /// <paramref name="lead"/> starts the first paragraph; <paramref name="style"/> goes on every paragraph (tip shading).
    /// </summary>
    private static void AppendRtfText(StringBuilder sb, IReadOnlyList<Block> blocks, string? lead, int spaceBefore, string style, bool keepWithImage,
        bool inTable = false)
    {
        var list = RichText.Renumber(blocks);
        string cell = inTable ? @"\intbl" : "";
        if (inTable && list.Count == 0)
        {
            sb.Append(@"{\pard\intbl ").Append(lead ?? "").Append(@"\cell}"); // a table cell can't be left out
            return;
        }
        if (lead is not null && list is [{ IsListItem: true }, ..])
        {
            sb.Append(@"{\pard").Append(cell).Append(@"\sb").Append(spaceBefore).Append(@"\sa40").Append(keepWithImage ? @"\keepn " : " ").Append(style)
              .Append(lead).Append(@"\par}");
            lead = null;
            spaceBefore = 0;
        }
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            bool first = i == 0, last = i == list.Count - 1;
            sb.Append(@"{\pard").Append(cell).Append(@"\sb").Append(first ? spaceBefore : 0).Append(@"\sa").Append(last ? (inTable ? 0 : 120) : 40);
            if (keepWithImage || !last) sb.Append(@"\keepn");
            if (b.IsListItem)
            {
                int indent = 360 * (b.Level + 1);
                sb.Append(@"\li").Append(indent).Append(@"\fi-360\tx").Append(indent);
            }
            sb.Append(' ').Append(style);
            if (first && lead is not null) sb.Append(lead);
            if (b.Kind == BlockKind.Bullet) sb.Append(b.Level == 0 ? @"\u8226?" : @"\u9702?").Append(@"\tab ");
            else if (b.Kind == BlockKind.Number) sb.Append(b.Number).Append(@".\tab ");
            foreach (var span in ExportCommon.Emphasize(b))
            {
                string on = (span.Bold ? @"\b" : "") + (span.Italic ? @"\i" : "") + (span.Underline ? @"\ul" : "");
                string off = (span.Bold ? @"\b0" : "") + (span.Italic ? @"\i0" : "") + (span.Underline ? @"\ulnone" : "");
                sb.Append(on.Length > 0 ? "{" + on + " " + Esc(span.Text) + off + "}" : Esc(span.Text));
            }
            // The last paragraph in a table cell ends the cell.
            sb.Append(inTable && last ? @"\cell}" : @"\par}");
        }
    }

    private static void AppendHex(StringBuilder sb, byte[] bytes)
    {
        const string hex = "0123456789abcdef";
        for (int i = 0; i < bytes.Length; i++)
        {
            sb.Append(hex[bytes[i] >> 4]).Append(hex[bytes[i] & 0xF]);
            if (i % 64 == 63) sb.Append("\r\n");
        }
    }

    private static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '{': sb.Append(@"\{"); break;
                case '}': sb.Append(@"\}"); break;
                case '\n': sb.Append(@"\line "); break;
                case '\r': break;
                default:
                    if (c < 128) sb.Append(c);
                    else sb.Append(@"\u").Append((short)c).Append('?');
                    break;
            }
        }
        return sb.ToString();
    }
}
