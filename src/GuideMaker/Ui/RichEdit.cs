using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using GuideMaker.Models;
using Block = GuideMaker.Models.Block;
using TextSpan = GuideMaker.Models.Span;
using WpfBlock = System.Windows.Documents.Block;
using WpfList = System.Windows.Documents.List;

namespace GuideMaker.Ui;

/// <summary>
/// The text box for a step's or a text item's description, with formatting: Ctrl+B, Ctrl+I, Ctrl+U, and bulleted
/// (Ctrl+Shift+L) and numbered (Ctrl+Shift+N) lists; Tab and Shift+Tab indent a list item. Its DataContext is the
/// <see cref="Step"/>: it shows the step's formatted text and writes every change back to
/// <see cref="Step.Description"/> (plain) and <see cref="Step.RichText"/>.
/// </summary>
public sealed class RichEdit : RichTextBox
{
    private Step? _step;
    private bool _writing;   // our own change to the step: don't reload the document for it
    private bool _loading;   // filling the document: don't write it back
    private bool _reloadPending;

    public static readonly DependencyProperty IsBoldProperty = DependencyProperty.Register(nameof(IsBold), typeof(bool), typeof(RichEdit));
    public static readonly DependencyProperty IsItalicProperty = DependencyProperty.Register(nameof(IsItalic), typeof(bool), typeof(RichEdit));
    public static readonly DependencyProperty IsUnderlineProperty = DependencyProperty.Register(nameof(IsUnderline), typeof(bool), typeof(RichEdit));
    public static readonly DependencyProperty IsBulletedProperty = DependencyProperty.Register(nameof(IsBulleted), typeof(bool), typeof(RichEdit));
    public static readonly DependencyProperty IsNumberedProperty = DependencyProperty.Register(nameof(IsNumbered), typeof(bool), typeof(RichEdit));

    /// <summary>Whether the selection (or the caret) is bold, and so on: the formatting buttons light up to match.</summary>
    public bool IsBold { get => (bool)GetValue(IsBoldProperty); private set => SetValue(IsBoldProperty, value); }
    public bool IsItalic { get => (bool)GetValue(IsItalicProperty); private set => SetValue(IsItalicProperty, value); }
    public bool IsUnderline { get => (bool)GetValue(IsUnderlineProperty); private set => SetValue(IsUnderlineProperty, value); }
    public bool IsBulleted { get => (bool)GetValue(IsBulletedProperty); private set => SetValue(IsBulletedProperty, value); }
    public bool IsNumbered { get => (bool)GetValue(IsNumberedProperty); private set => SetValue(IsNumberedProperty, value); }

    public RichEdit()
    {
        AcceptsReturn = true;
        AcceptsTab = true; // WPF only allows indenting list items when Tab is accepted; outside lists Tab still moves on
        IsUndoEnabled = true;
        Document = NewDocument();
        DataContextChanged += (_, e) => Attach(e.NewValue as Step);
        // Listen to the step only while on screen, so a card that's scrolled away isn't kept alive by its step.
        Loaded += (_, _) => { Listen(true); ReloadIfChanged(); };
        Unloaded += (_, _) => Listen(false);
        TextChanged += (_, _) => WriteBack();
        SelectionChanged += (_, _) => UpdateFormatState();
        DataObject.AddPastingHandler(this, OnPaste);
    }

    // ---------------- Step <-> document ----------------

    private void Attach(Step? step)
    {
        Listen(false);
        _step = step;
        if (IsLoaded) Listen(true);
        Load();
    }

    private void Listen(bool on)
    {
        if (_step is null) return;
        _step.PropertyChanged -= Step_PropertyChanged;
        if (on) _step.PropertyChanged += Step_PropertyChanged;
    }

    private void ReloadIfChanged()
    {
        if (_step is not null && RichText.Serialize(Read(Document)) != RichText.Serialize(_step.Blocks())) Load();
    }

    private void Step_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_writing || _reloadPending || e.PropertyName is not (nameof(Step.Description) or nameof(Step.RichText))) return;
        // Changed from outside (a recording working out the description, or the text and then its formatting set
        // one after the other): once the changes are done, show the new text if it's different.
        _reloadPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
        {
            _reloadPending = false;
            ReloadIfChanged();
        });
    }

    private void Load()
    {
        _loading = true;
        try
        {
            var doc = NewDocument();
            if (_step is not null) Fill(doc, _step.Blocks());
            Document = doc;
            CaretPosition = Document.ContentEnd;
        }
        finally { _loading = false; }
        UpdateFormatState();
    }

    private void WriteBack()
    {
        if (_loading || _step is null) return;
        var blocks = Read(Document);
        _writing = true;
        try
        {
            _step.Description = RichText.Plain(blocks);
            _step.RichText = RichText.HasFormatting(blocks) ? RichText.Serialize(blocks) : null;
        }
        finally { _writing = false; }
    }

    private static FlowDocument NewDocument()
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0) };
        // Implicit styles also apply to paragraphs and lists the editor makes as you type.
        var p = new Style(typeof(Paragraph));
        p.Setters.Add(new Setter(WpfBlock.MarginProperty, new Thickness(0, 0, 0, 3)));
        doc.Resources.Add(typeof(Paragraph), p);
        var l = new Style(typeof(WpfList));
        l.Setters.Add(new Setter(WpfBlock.MarginProperty, new Thickness(0, 0, 0, 3)));
        l.Setters.Add(new Setter(WpfBlock.PaddingProperty, new Thickness(22, 0, 0, 0)));
        doc.Resources.Add(typeof(WpfList), l);
        return doc;
    }

    /// <summary>Puts formatted text into a document: paragraphs, and lists nested by level.</summary>
    public static void Fill(FlowDocument doc, IReadOnlyList<Block> blocks)
    {
        doc.Blocks.Clear();
        // The list open at each level, and the item the next deeper list goes into.
        var lists = new List<(WpfList List, ListItem? LastItem)>();
        foreach (var b in blocks)
        {
            var para = new Paragraph();
            foreach (var s in b.Spans) para.Inlines.Add(ToRun(s));
            if (!b.IsListItem)
            {
                lists.Clear();
                doc.Blocks.Add(para);
                continue;
            }
            int level = Math.Min(b.Level, lists.Count); // can't skip a level
            var marker = b.Kind == BlockKind.Number ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc;
            while (lists.Count > level + 1) lists.RemoveAt(lists.Count - 1);
            if (lists.Count == level + 1 && lists[level].List.MarkerStyle != marker) lists.RemoveAt(level);
            if (lists.Count == level)
            {
                var list = new WpfList { MarkerStyle = marker };
                if (level == 0) doc.Blocks.Add(list);
                else if (lists[level - 1].LastItem is { } parent) parent.Blocks.Add(list);
                else doc.Blocks.Add(list);
                lists.Add((list, null));
            }
            var item = new ListItem(para);
            lists[level].List.ListItems.Add(item);
            lists[level] = (lists[level].List, item);
        }
        if (doc.Blocks.Count == 0) doc.Blocks.Add(new Paragraph());
    }

    private static Run ToRun(TextSpan s)
    {
        var run = new Run(s.Text);
        if (s.Bold) run.FontWeight = FontWeights.Bold;
        if (s.Italic) run.FontStyle = FontStyles.Italic;
        if (s.Underline) run.TextDecorations = TextDecorations.Underline;
        return run;
    }

    /// <summary>Reads formatted text out of a document.</summary>
    public static List<Block> Read(FlowDocument doc)
    {
        var blocks = new List<Block>();
        foreach (var b in doc.Blocks) ReadBlock(b, blocks, -1, BlockKind.Paragraph);
        // Drop the empty paragraph a list or the end of the text leaves behind, but keep blank lines between text.
        while (blocks.Count > 1 && blocks[^1].Spans.Count == 0) blocks.RemoveAt(blocks.Count - 1);
        return RichText.Renumber(blocks);
    }

    private static void ReadBlock(WpfBlock block, List<Block> into, int level, BlockKind kind)
    {
        switch (block)
        {
            case Paragraph p:
                // A line break inside a paragraph (Shift+Enter) starts a new line, which is a new paragraph here.
                var lines = ReadInlines(p.Inlines);
                for (int i = 0; i < lines.Count; i++)
                {
                    bool item = level >= 0 && i == 0;
                    into.Add(new Block(item ? kind : BlockKind.Paragraph, lines[i], item ? level : 0));
                }
                break;
            case WpfList list:
                var k = list.MarkerStyle is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin
                        or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman
                    ? BlockKind.Number : BlockKind.Bullet;
                foreach (var li in list.ListItems)
                {
                    bool first = true;
                    foreach (var child in li.Blocks)
                    {
                        if (child is Paragraph para && !first)
                        {
                            // A second paragraph in the same item joins the item's text.
                            var more = ReadInlines(para.Inlines).SelectMany(x => x.Prepend(new TextSpan(" "))).ToList();
                            if (into.Count > 0) into[^1] = into[^1] with { Spans = RichText.Merge(into[^1].Spans.Concat(more)) };
                            continue;
                        }
                        ReadBlock(child, into, level + 1, k);
                        first = false;
                    }
                }
                break;
            case Section section:
                foreach (var child in section.Blocks) ReadBlock(child, into, level, kind);
                break;
            default:
                // Tables, pictures... aren't supported: keep any text.
                string text = new TextRange(block.ContentStart, block.ContentEnd).Text.Trim();
                if (text.Length > 0) into.Add(new Block(BlockKind.Paragraph, [new TextSpan(text)]));
                break;
        }
    }

    /// <summary>The text of a paragraph's inlines, split into lines at line breaks.</summary>
    private static List<List<TextSpan>> ReadInlines(InlineCollection inlines)
    {
        var lines = new List<List<TextSpan>> { new() };
        void Walk(IEnumerable<Inline> items)
        {
            foreach (var inline in items)
            {
                switch (inline)
                {
                    case Run run:
                        lines[^1].Add(new TextSpan(run.Text.Replace("\r", "").Replace("\n", " "),
                            run.FontWeight.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight(),
                            run.FontStyle == FontStyles.Italic || run.FontStyle == FontStyles.Oblique,
                            HasUnderline(run)));
                        break;
                    case LineBreak:
                        lines.Add(new List<TextSpan>());
                        break;
                    case System.Windows.Documents.Span span:
                        Walk(span.Inlines);
                        break;
                    case InlineUIContainer:
                        break;
                }
            }
        }
        Walk(inlines);
        return lines.Select(RichText.Merge).ToList();
    }

    private static bool HasUnderline(Inline inline)
    {
        for (DependencyObject? d = inline; d is Inline i; d = i.Parent)
            if (i.TextDecorations?.Any(t => t.Location == TextDecorationLocation.Underline) == true) return true;
        return false;
    }

    // ---------------- Editing ----------------

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        // RichTextBox's own shortcuts for alignment, font size and sub/superscript make formatting that guides
        // don't keep, so they do nothing here.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) &&
            e.Key is Key.E or Key.J or Key.L or Key.R or Key.OemOpenBrackets or Key.OemCloseBrackets or Key.OemPlus &&
            !(e.Key == Key.L && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) // Ctrl+Shift+L is bullets
        {
            e.Handled = true;
            return;
        }
        // Tab and Shift+Tab indent a list item (putting it under the one above), otherwise move to the next box.
        if (e.Key == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift)
        {
            bool back = Keyboard.Modifiers == ModifierKeys.Shift;
            if (InList()) (back ? EditingCommands.DecreaseIndentation : EditingCommands.IncreaseIndentation).Execute(null, this);
            else MoveFocus(new TraversalRequest(back ? FocusNavigationDirection.Previous : FocusNavigationDirection.Next));
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    private bool InList() => Selection.Start.Paragraph?.Parent is ListItem;

    /// <summary>Pasted text arrives as plain text: fonts, colours and pictures from other programs aren't kept.</summary>
    private static void OnPaste(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetData(DataFormats.UnicodeText) is string text)
            e.DataObject = new DataObject(DataFormats.UnicodeText, text);
        else
            e.CancelCommand();
    }

    private void UpdateFormatState()
    {
        var sel = Selection;
        IsBold = sel.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w.ToOpenTypeWeight() >= FontWeights.SemiBold.ToOpenTypeWeight();
        IsItalic = sel.GetPropertyValue(TextElement.FontStyleProperty) is FontStyle s && s == FontStyles.Italic;
        IsUnderline = sel.GetPropertyValue(Inline.TextDecorationsProperty) is TextDecorationCollection d && d.Any(t => t.Location == TextDecorationLocation.Underline);
        var list = (sel.Start.Paragraph?.Parent as ListItem)?.List;
        IsNumbered = list is { MarkerStyle: TextMarkerStyle.Decimal };
        IsBulleted = list is not null && !IsNumbered;
    }

    /// <summary>Selects all the text, ready to type over (as a TextBox's SelectAll does).</summary>
    public void SelectAllText() => Selection.Select(Document.ContentStart, Document.ContentEnd);
}
