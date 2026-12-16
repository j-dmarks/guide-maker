using System.Text;
using System.Text.RegularExpressions;

namespace GuideMaker.Models;

/// <summary>What a block of formatted text is: an ordinary paragraph, or an item in a bulleted or numbered list.</summary>
public enum BlockKind { Paragraph, Bullet, Number }

/// <summary>A piece of text with one formatting.</summary>
public readonly record struct Span(string Text, bool Bold = false, bool Italic = false, bool Underline = false)
{
    public bool SameFormat(Span other) => Bold == other.Bold && Italic == other.Italic && Underline == other.Underline;
}

/// <summary>
/// A paragraph or list item. <see cref="Level"/> is how far a list item is indented (0 or more; paragraphs are 0).
/// <see cref="Number"/> is a numbered item's number, worked out by <see cref="RichText.Renumber"/>.
/// </summary>
public sealed record Block(BlockKind Kind, IReadOnlyList<Span> Spans, int Level = 0, int Number = 0)
{
    public string Text => string.Concat(Spans.Select(s => s.Text));
    public bool IsListItem => Kind != BlockKind.Paragraph;
}

/// <summary>
/// Formatted text for steps and text: bold, italic, underline, and bulleted and numbered lists (which can be
/// indented under each other). It's saved in <see cref="Step.RichText"/> as a small Markdown-like markup, next to
/// the plain <see cref="Step.Description"/>, which older versions of Guide Maker read:
/// <list type="bullet">
/// <item>one line per paragraph or list item; "- " starts a bullet and "1. " a numbered item, after two spaces per
///   level of indent;</item>
/// <item>**bold**, *italic*, __underline__;</item>
/// <item>a backslash makes the next character ordinary text.</item>
/// </list>
/// Only Guide Maker writes it, so the rules can be strict and simple.
/// </summary>
public static partial class RichText
{
    /// <summary>
    /// The formatted text to show for a step: its <paramref name="richText"/> while that still says the same as the
    /// plain <paramref name="description"/>, otherwise the description as plain paragraphs (for example after a
    /// recording rewrote the description, or for guides saved before formatting existed).
    /// </summary>
    public static List<Block> Of(string description, string? richText)
    {
        if (!string.IsNullOrEmpty(richText))
        {
            var blocks = Parse(richText);
            if (Plain(blocks) == Normalize(description)) return blocks;
        }
        return FromPlain(description);
    }

    /// <summary>Plain text as paragraphs, one per line, with no formatting.</summary>
    public static List<Block> FromPlain(string text) =>
        Normalize(text).Split('\n').Select(line => new Block(BlockKind.Paragraph, line.Length == 0 ? [] : [new Span(line)])).ToList();

    /// <summary>
    /// The plain text of formatted text, as saved in <see cref="Step.Description"/>: one line per block,
    /// "• " in front of bullets and "1. " in front of numbered items, indented two spaces per level.
    /// </summary>
    public static string Plain(IEnumerable<Block> blocks)
    {
        var lines = new List<string>();
        foreach (var b in Renumber(blocks))
        {
            string indent = new(' ', 2 * b.Level);
            lines.Add(b.Kind switch
            {
                BlockKind.Bullet => indent + "• " + b.Text,
                BlockKind.Number => indent + b.Number + ". " + b.Text,
                _ => b.Text
            });
        }
        return string.Join("\n", lines);
    }

    /// <summary>True if any text is bold, italic or underlined, or anything is a list item.</summary>
    public static bool HasFormatting(IEnumerable<Block> blocks) =>
        blocks.Any(b => b.IsListItem || b.Spans.Any(s => s.Bold || s.Italic || s.Underline));

    /// <summary>
    /// Numbers numbered items 1, 2, 3... Numbering carries on past items indented further under an item (so a
    /// numbered step can have bullets under it), and starts again after a paragraph or a bullet at the same level.
    /// </summary>
    public static List<Block> Renumber(IEnumerable<Block> blocks)
    {
        var counters = new Dictionary<int, int>();
        var result = new List<Block>();
        foreach (var b in blocks)
        {
            if (!b.IsListItem) { counters.Clear(); result.Add(b with { Level = 0, Number = 0 }); continue; }
            foreach (int deeper in counters.Keys.Where(l => l > b.Level).ToList()) counters.Remove(deeper);
            if (b.Kind == BlockKind.Number)
            {
                int n = counters.GetValueOrDefault(b.Level) + 1;
                counters[b.Level] = n;
                result.Add(b with { Number = n });
            }
            else
            {
                counters.Remove(b.Level);
                result.Add(b with { Number = 0 });
            }
        }
        return result;
    }

    // ---------------- Markup ----------------

    public static string Serialize(IEnumerable<Block> blocks)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (var b in blocks)
        {
            if (!first) sb.Append('\n');
            first = false;
            if (b.IsListItem)
            {
                sb.Append(' ', 2 * Math.Max(0, b.Level));
                sb.Append(b.Kind == BlockKind.Bullet ? "- " : "1. ");
            }
            int start = sb.Length;
            foreach (var span in Merge(b.Spans))
            {
                if (span.Text.Length == 0) continue;
                // Markers go inside any spaces at the ends, so "**bold** text" doesn't become "**bold **text".
                string text = span.Text;
                string lead = text[..(text.Length - text.TrimStart().Length)];
                string trail = text[text.TrimEnd().Length..];
                string core = text.Trim();
                string open = (span.Underline ? "__" : "") + (span.Bold ? "**" : "") + (span.Italic ? "*" : "");
                string close = (span.Italic ? "*" : "") + (span.Bold ? "**" : "") + (span.Underline ? "__" : "");
                sb.Append(Escape(lead));
                if (core.Length > 0) sb.Append(open).Append(Escape(core)).Append(close);
                sb.Append(Escape(trail));
            }
            // A paragraph that would read as a list item ("- x", "2. x") or start with spaces keeps its first character literal.
            if (!b.IsListItem && sb.Length > start && (sb[start] == ' ' || ListStart().IsMatch(sb.ToString(start, sb.Length - start))))
                sb.Insert(start, '\\');
        }
        return sb.ToString();
    }

    public static List<Block> Parse(string markup)
    {
        var blocks = new List<Block>();
        foreach (string raw in Normalize(markup).Split('\n'))
        {
            string line = raw;
            var kind = BlockKind.Paragraph;
            int level = 0;
            var m = ListItem().Match(line);
            if (m.Success)
            {
                level = m.Groups[1].Length / 2;
                kind = m.Groups[2].Value == "-" ? BlockKind.Bullet : BlockKind.Number;
                line = line[m.Length..];
            }
            blocks.Add(new Block(kind, ParseInline(line), level));
        }
        return Renumber(blocks);
    }

    private static List<Span> ParseInline(string text)
    {
        var spans = new List<Span>();
        var sb = new StringBuilder();
        bool bold = false, italic = false, underline = false;
        void Flush()
        {
            if (sb.Length > 0) spans.Add(new Span(sb.ToString(), bold, italic, underline));
            sb.Clear();
        }
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length) { sb.Append(text[++i]); continue; }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*') { Flush(); bold = !bold; i++; continue; }
            if (c == '_' && i + 1 < text.Length && text[i + 1] == '_') { Flush(); underline = !underline; i++; continue; }
            if (c == '*') { Flush(); italic = !italic; continue; }
            sb.Append(c);
        }
        Flush();
        return Merge(spans);
    }

    /// <summary>Joins neighbouring spans with the same formatting, and drops empty ones.</summary>
    public static List<Span> Merge(IEnumerable<Span> spans)
    {
        var result = new List<Span>();
        foreach (var s in spans)
        {
            if (s.Text.Length == 0) continue;
            if (result.Count > 0 && result[^1].SameFormat(s)) result[^1] = result[^1] with { Text = result[^1].Text + s.Text };
            else result.Add(s);
        }
        return result;
    }

    private static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '*' or '_') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    [GeneratedRegex(@"^( *)(-|\d+\.) ")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^(-|\d+\.) ")]
    private static partial Regex ListStart();
}
