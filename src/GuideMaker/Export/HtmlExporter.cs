using System.IO;
using System.Net;
using System.Text;
using GuideMaker.Models;

namespace GuideMaker.Export;

public enum ImageEmbedding
{
    /// <summary>file:///C:/... links. Desktop Outlook and Word embed these when pasted.</summary>
    LocalFiles,
    /// <summary>data:image/png;base64,... Self-contained; used for .html export and web mail.</summary>
    DataUri
}

/// <summary>Builds email-friendly HTML (inline styles only, no CSS classes) for a guide.</summary>
public static class HtmlExporter
{
    private const string Font = "font-family:'Segoe UI',Calibri,Arial,sans-serif;";

    public static string BuildFragment(ExportGuide guide, ImageEmbedding embedding)
    {
        var sb = new StringBuilder();
        sb.Append($"<div style=\"{Font}color:#222;\">");
        sb.Append($"<h2 style=\"{Font}font-size:18pt;margin:0 0 12px 0;\">{Enc(guide.Title)}</h2>");

        foreach (var step in guide.Steps)
        {
            switch (step.Kind)
            {
                case StepKind.Heading when step.IsSubsection:
                    sb.Append($"<h4 style=\"{Font}font-size:12pt;color:#222;margin:20px 0 2px 0;\">{Text(step.Description)}</h4>");
                    break;
                case StepKind.Heading:
                    sb.Append($"<h3 style=\"{Font}font-size:14pt;color:#222;margin:28px 0 4px 0;padding-bottom:4px;" +
                              $"border-bottom:2px solid #FF7A00;\">{Text(step.Description)}</h3>");
                    break;
                case StepKind.Note when step.IsTip:
                    // A table, because email programs ignore a styled div's background more often than a cell's.
                    sb.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" " +
                              $"style=\"border-collapse:collapse;margin:14px 0 6px 0;width:100%;max-width:{ExportCommon.MaxImageWidth}px;\"><tr>" +
                              $"<td style=\"{Font}font-size:11pt;background:{TipBg};border-left:4px solid {TipBorder};padding:10px 14px;\">");
                    AppendBody(sb, step, embedding, "&#x1F4A1; <b>Tip:</b> ", ExportCommon.MaxImageWidth - 32);
                    sb.Append("</td></tr></table>");
                    break;
                case StepKind.Note:
                    sb.Append("<div style=\"margin:14px 0 6px 0;\">");
                    AppendBody(sb, step, embedding, null, ExportCommon.MaxImageWidth);
                    sb.Append("</div>");
                    break;
                default:
                    sb.Append("<div style=\"margin:18px 0 6px 0;\">");
                    AppendBody(sb, step, embedding, $"<b>Step {step.Number}.</b> ", ExportCommon.MaxImageWidth);
                    sb.Append("</div>");
                    break;
            }
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    /// <summary>
    /// An item's text and screenshot: the screenshot under the text, or beside it in a table (email programs lay
    /// out tables more reliably than floating pictures).
    /// </summary>
    private static void AppendBody(StringBuilder sb, ExportStep step, ImageEmbedding embedding, string? lead, int maxImageWidth)
    {
        if (!ExportCommon.HasImage(step))
        {
            AppendText(sb, step.Text, lead);
            return;
        }
        if (!step.IsBeside)
        {
            AppendText(sb, step.Text, lead);
            sb.Append($"<p style=\"margin:6px 0 0 0;\">{Img(step, embedding, maxImageWidth)}</p>");
            return;
        }
        var (w, _) = ExportCommon.FitWidth(step.ImagePath!, ExportCommon.BesideImageWidth);
        string picture = $"<td valign=\"top\" width=\"{w + 16}\" style=\"vertical-align:top;width:{w + 16}px;" +
                         $"padding:{(step.Side == ImageSide.Left ? "2px 16px 0 0" : "2px 0 0 16px")};\">{Img(step, embedding, ExportCommon.BesideImageWidth)}</td>";
        sb.Append("<table role=\"presentation\" cellpadding=\"0\" cellspacing=\"0\" style=\"border-collapse:collapse;width:100%;\"><tr>");
        if (step.Side == ImageSide.Left) sb.Append(picture);
        sb.Append("<td valign=\"top\" style=\"vertical-align:top;\">");
        AppendText(sb, step.Text, lead);
        sb.Append("</td>");
        if (step.Side == ImageSide.Right) sb.Append(picture);
        sb.Append("</tr></table>");
    }

    private static string Img(ExportStep step, ImageEmbedding embedding, int maxWidth)
    {
        var (w, h) = ExportCommon.FitWidth(step.ImagePath!, maxWidth);
        string src = embedding == ImageEmbedding.DataUri
            ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(step.ImagePath!))
            : new Uri(step.ImagePath!).AbsoluteUri;
        return $"<img src=\"{src}\" width=\"{w}\" height=\"{h}\" alt=\"{Enc(step.ImageAlt)}\" " +
               $"style=\"width:{w}px;height:{h}px;border:1px solid #d0d0d0;\">";
    }

    private const string TipBg = "#FFF6DB";
    private const string TipBorder = "#F2B705";
    private const string Para = "font-size:11pt;margin:0;";

    /// <summary>
    /// Formatted text as paragraphs and lists. <paramref name="lead"/> (already HTML, such as "Step 3.") starts the
    /// first paragraph, or has a line of its own when the text starts with a list.
    /// </summary>
    private static void AppendText(StringBuilder sb, IReadOnlyList<Block> blocks, string? lead)
    {
        var nodes = ExportCommon.Tree(blocks);
        if (lead is not null && nodes is not [ParagraphNode, ..])
        {
            sb.Append($"<p style=\"{Font}{Para}\">{lead.TrimEnd()}</p>");
            lead = null;
        }
        foreach (var node in nodes)
        {
            switch (node)
            {
                case ParagraphNode p:
                    sb.Append($"<p style=\"{Font}{Para}\">");
                    if (lead is not null) { sb.Append(lead); lead = null; }
                    // An empty paragraph is a blank line, as it is in the app.
                    if (p.Block.Spans.Count == 0) sb.Append("&nbsp;");
                    else AppendSpans(sb, p.Block);
                    sb.Append("</p>");
                    break;
                case ListNode list:
                    AppendList(sb, list, top: true);
                    break;
            }
        }
    }

    private static void AppendList(StringBuilder sb, ListNode list, bool top)
    {
        string tag = list.Kind == BlockKind.Number ? "ol" : "ul";
        string type = list.Kind == BlockKind.Number ? "" : top ? " type=\"disc\"" : " type=\"circle\"";
        sb.Append($"<{tag}{type} style=\"{Font}font-size:11pt;margin:{(top ? "4px 0" : "2px 0")};padding-left:26px;\">");
        foreach (var item in list.Items)
        {
            sb.Append("<li style=\"margin:2px 0;\">");
            AppendSpans(sb, item.Block);
            foreach (var child in item.Lists) AppendList(sb, child, top: false);
            sb.Append("</li>");
        }
        sb.Append($"</{tag}>");
    }

    private static void AppendSpans(StringBuilder sb, Block block)
    {
        foreach (var span in ExportCommon.Emphasize(block))
        {
            string text = Text(span.Text);
            if (span.Underline) text = $"<u>{text}</u>";
            if (span.Italic) text = $"<i>{text}</i>";
            if (span.Bold) text = $"<b>{text}</b>";
            sb.Append(text);
        }
    }

    /// <summary>Encoded text with line breaks kept (notes can have several lines).</summary>
    private static string Text(string s) => Enc(s.Replace("\r\n", "\n")).Replace("\n", "<br>");

    public static string BuildDocument(ExportGuide guide) =>
        "<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>" + Enc(guide.Title) + "</title></head>" +
        "<body style=\"max-width:720px;margin:24px auto;padding:0 16px;\">" +
        BuildFragment(guide, ImageEmbedding.DataUri) + "</body></html>";

    public static void Save(ExportGuide guide, string path) =>
        File.WriteAllText(path, BuildDocument(guide), new UTF8Encoding(false));

    /// <summary>HTML-encodes and also turns every non-ASCII character into an entity, so clipboard byte offsets are simple.</summary>
    internal static string Enc(string s)
    {
        var encoded = WebUtility.HtmlEncode(s);
        var sb = new StringBuilder(encoded.Length);
        foreach (char c in encoded)
        {
            if (c < 128) sb.Append(c);
            else sb.Append("&#").Append((int)c).Append(';');
        }
        return sb.ToString();
    }
}
