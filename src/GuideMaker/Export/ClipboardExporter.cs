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
                case StepKind.Heading:
                    sb.AppendLine().AppendLine(s.Description).AppendLine(new string('-', Math.Min(60, Math.Max(3, s.Description.Length))));
                    break;
                case StepKind.Note:
                    sb.AppendLine(s.Description.Replace("\r\n", "\n").Replace("\n", Environment.NewLine));
                    break;
                default:
                    sb.AppendLine($"Step {s.Number}. {s.Description}");
                    break;
            }
        }
        return sb.ToString();
    }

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
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0{\fonttbl{\f0\fswiss Segoe UI;}}\f0\fs22 ");
        sb.Append(@"{\pard\sa200\b\fs36 ").Append(Esc(guide.Title)).Append(@"\par}");

        foreach (var step in guide.Steps)
        {
            if (step.Kind == StepKind.Heading)
            {
                sb.Append(@"{\pard\sb400\sa120\keepn\b\fs28 ").Append(Esc(step.Description)).Append(@"\par}");
                continue;
            }
            sb.Append(step.Kind == StepKind.Note
                ? @"{\pard\sb200\sa120 "
                : @"{\pard\sb240\sa120\keepn\b Step " + step.Number + @".\b0  ");
            foreach (var run in ExportCommon.Runs(step.Description))
                sb.Append(run.Bold ? @"\b " + Esc(run.Text) + @"\b0 " : Esc(run.Text));
            sb.Append(@"\par}");

            if (ExportCommon.HasImage(step))
            {
                var (pw, ph) = ExportCommon.PngSize(step.ImagePath!);
                var (dw, dh) = ExportCommon.FitWidth(step.ImagePath!, ExportCommon.MaxImageWidth);
                sb.Append(@"{\pard\sa120{\pict\pngblip")
                  .Append(@"\picw").Append(pw).Append(@"\pich").Append(ph)
                  .Append(@"\picwgoal").Append(dw * 15).Append(@"\pichgoal").Append(dh * 15).Append(' ');
                AppendHex(sb, File.ReadAllBytes(step.ImagePath!));
                sb.Append(@"}\par}");
            }
        }
        sb.Append('}');
        return sb.ToString();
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
