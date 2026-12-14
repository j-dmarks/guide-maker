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
                case StepKind.Heading:
                    sb.Append($"<h3 style=\"{Font}font-size:14pt;color:#222;margin:28px 0 4px 0;padding-bottom:4px;" +
                              $"border-bottom:2px solid #FF7A00;\">{Text(step.Description)}</h3>");
                    break;
                case StepKind.Note:
                    sb.Append($"<p style=\"{Font}font-size:11pt;margin:14px 0 6px 0;\">");
                    AppendRuns(sb, step.Description);
                    sb.Append("</p>");
                    break;
                default:
                    sb.Append($"<p style=\"{Font}font-size:11pt;margin:18px 0 6px 0;\"><b>Step {step.Number}.</b> ");
                    AppendRuns(sb, step.Description);
                    sb.Append("</p>");
                    break;
            }

            if (ExportCommon.HasImage(step))
            {
                var (w, h) = ExportCommon.FitWidth(step.ImagePath!, ExportCommon.MaxImageWidth);
                string src = embedding == ImageEmbedding.DataUri
                    ? "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(step.ImagePath!))
                    : new Uri(step.ImagePath!).AbsoluteUri;
                sb.Append($"<p style=\"margin:0 0 6px 0;\"><img src=\"{src}\" width=\"{w}\" height=\"{h}\" " +
                          $"alt=\"Step {step.Number}\" style=\"width:{w}px;height:{h}px;border:1px solid #d0d0d0;\"></p>");
            }
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    private static void AppendRuns(StringBuilder sb, string description)
    {
        foreach (var run in ExportCommon.Runs(description))
            sb.Append(run.Bold ? $"<b>{Text(run.Text)}</b>" : Text(run.Text));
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
