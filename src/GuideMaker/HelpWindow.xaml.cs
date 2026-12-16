using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GuideMaker.Ui;
using GuideMaker.Updates;

namespace GuideMaker;

/// <summary>
/// How to use Guide Maker. The text is in Help/Help.md, in a small subset of Markdown:
/// "## Title {#id}" starts a part (listed in the contents), "### " a subheading, "- " and "1. " lists,
/// "> " a tip, "| a | b |" a two-column table, and **bold**, *italic*, `key` and [link](https://...) or [link](#id) inside text.
/// </summary>
public partial class HelpWindow : Window
{
    public sealed record Part(string Id, string Title, FrameworkElement Element);

    private static HelpWindow? _open;
    private readonly List<Part> _parts = new();
    private bool _syncing; // the contents are following the scroll position, so don't scroll back
    private Part? _jumpedTo; // set while scrolling to a part chosen in the contents
    private int _goToRequest; // counts GoTo calls, so a delayed one never overrides a newer one

    /// <summary>Shows the help (only one window at a time), at a part such as "shortcuts" or "about".</summary>
    public static HelpWindow ShowHelp(string? topic = null)
    {
        if (_open is null)
        {
            _open = new HelpWindow();
            _open.Closed += (_, _) => _open = null;
            _open.Show();
        }
        else
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
        }
        _open.GoTo(topic ?? "start");
        return _open;
    }

    public HelpWindow()
    {
        InitializeComponent();
        TitleBar.Follow(this, "WindowBg");
        VersionText.Text = $"Guide Maker {UpdateService.Format(UpdateService.CurrentVersion)}";
        Build(LoadText());
        AddAbout();
        Contents.ItemsSource = _parts;
        // The page starts at the top anyway. Selecting through Contents_SelectionChanged would queue a scroll to the top
        // that runs after ShowHelp's GoTo, and undo it.
        _syncing = true;
        Contents.SelectedIndex = 0;
        _syncing = false;
    }

    public IReadOnlyList<Part> Parts => _parts;

    private static string LoadText()
    {
        using var stream = typeof(HelpWindow).Assembly.GetManifestResourceStream("GuideMaker.Help.md")
                           ?? throw new InvalidOperationException("The help text is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // ---------------- Navigation ----------------

    /// <summary>Scrolls so the part starts at the top of the page.</summary>
    public void GoTo(string id)
    {
        if (_parts.FirstOrDefault(p => p.Id == id) is not { } part) return;
        int request = ++_goToRequest;
        void Scroll()
        {
            if (request != _goToRequest) return; // another part was asked for since
            UpdateLayout(); // where the part is depends on the page being laid out at the window's size
            double y = part.Element.TranslatePoint(new Point(0, 0), Body).Y;
            _syncing = true;
            Contents.SelectedItem = part;
            _syncing = false;
            // The last parts may be too short to reach the top; keep them selected rather than the one the page stops at.
            _jumpedTo = part;
            Scroller.ScrollToVerticalOffset(part == _parts[0] ? 0 : y + Body.Margin.Top + 8);
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _jumpedTo = null);
        }
        if (IsLoaded) Scroll();
        else Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Scroll);
    }

    private void Contents_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && Contents.SelectedItem is Part p) GoTo(p.Id);
    }

    /// <summary>Highlights the part being read.</summary>
    private void Scroller_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_parts.Count == 0 || _jumpedTo is not null || e.VerticalChange == 0 && e.ExtentHeightChange == 0) return;
        Part current = _parts[0];
        if (Scroller.VerticalOffset >= Scroller.ScrollableHeight - 1 && Scroller.ScrollableHeight > 0) current = _parts[^1];
        else
            foreach (var p in _parts)
                if (p.Element.TranslatePoint(new Point(0, 0), Body).Y + Body.Margin.Top - 40 <= Scroller.VerticalOffset) current = p;
        if (ReferenceEquals(Contents.SelectedItem, current)) return;
        _syncing = true;
        Contents.SelectedItem = current;
        Contents.ScrollIntoView(current);
        _syncing = false;
    }

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) =>
        (Application.Current.MainWindow as MainWindow)?.CheckForUpdates(this);

    // ---------------- Building the page from Help.md ----------------

    private StackPanel? _part;
    private readonly List<string> _paragraph = new();
    private Grid? _table;
    private bool _inList;

    private void Build(string markdown)
    {
        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd();
            Match m;
            if (line.Length == 0) { Flush(); continue; }
            if (line.StartsWith("## ")) { Flush(); StartPart(line[3..]); continue; }
            if (line.StartsWith("### ")) { Flush(); Add(Subheading(line[4..])); continue; }
            if (line.StartsWith("- ")) { FlushParagraph(); EndTable(); Add(ListItem(null, line[2..])); _inList = true; continue; }
            if ((m = Regex.Match(line, @"^(\d+)\.\s+(.*)$")).Success)
            {
                FlushParagraph(); EndTable(); Add(ListItem(m.Groups[1].Value, m.Groups[2].Value)); _inList = true; continue;
            }
            if (line.StartsWith("> ")) { Flush(); Add(Tip(line[2..])); continue; }
            if (line.StartsWith('|')) { FlushParagraph(); EndList(); TableRow(line); continue; }
            EndList();
            _paragraph.Add(line.Trim());
        }
        Flush();
    }

    private void Flush()
    {
        FlushParagraph();
        EndTable();
        EndList();
    }

    private void FlushParagraph()
    {
        if (_paragraph.Count == 0) return;
        var text = Text(string.Join(" ", _paragraph));
        text.Margin = new Thickness(0, 0, 0, 12);
        Add(text);
        _paragraph.Clear();
    }

    private void EndList()
    {
        if (!_inList) return;
        _inList = false;
        Add(new FrameworkElement { Height = 6 });
    }

    private void Add(UIElement element)
    {
        if (_part is null) StartPart("Help");
        _part!.Children.Add(element);
    }

    private void StartPart(string heading)
    {
        // "Keyboard shortcuts {#shortcuts}": the id is what GoTo uses; otherwise it's made from the title.
        string id;
        var m = Regex.Match(heading, @"^(.*?)\s*\{#([\w-]+)\}$");
        if (m.Success) { heading = m.Groups[1].Value; id = m.Groups[2].Value; }
        else id = Regex.Replace(heading.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');

        _part = new StackPanel();
        var block = Live(new Border
        {
            Child = _part,
            BorderThickness = new Thickness(0, _parts.Count == 0 ? 0 : 1, 0, 0),
            Padding = new Thickness(0, _parts.Count == 0 ? 0 : 26, 0, 14),
        }, Border.BorderBrushProperty, "Border");
        _part.Children.Add(new TextBlock
        {
            Text = heading,
            FontFamily = (FontFamily)FindResource("DisplayFont"),
            FontSize = 22,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
        });
        Body.Children.Add(block);
        _parts.Add(new Part(id, heading, block));
    }

    private TextBlock Subheading(string text) => new()
    {
        Text = text,
        FontSize = 15,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 6, 0, 8),
        TextWrapping = TextWrapping.Wrap,
    };

    private FrameworkElement ListItem(string? number, string text)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        FrameworkElement marker = number is null
            ? Live(new TextBlock { Text = "•", FontSize = 16, Width = 20, Margin = new Thickness(4, -1, 0, 0) }, TextBlock.ForegroundProperty, "Accent")
            : Live(new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top,
                Child = Live(new TextBlock
                {
                    Text = number, FontSize = 12, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                }, TextBlock.ForegroundProperty, "AccentText"),
            }, Border.BackgroundProperty, "AccentSoft");
        var body = Text(text);
        Grid.SetColumn(body, 1);
        grid.Children.Add(marker);
        grid.Children.Add(body);
        return grid;
    }

    private FrameworkElement Tip(string text)
    {
        var panel = new DockPanel();
        var icon = Live(new TextBlock
        {
            Text = "", FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 16,
            Margin = new Thickness(0, 2, 12, 0), VerticalAlignment = VerticalAlignment.Top,
        }, TextBlock.ForegroundProperty, "Muted");
        panel.Children.Add(icon);
        panel.Children.Add(Text(text));
        return Card(new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 11, 16, 11), Margin = new Thickness(0, 2, 0, 14),
            Child = panel,
        }, "NoteBg", "NoteBorder");
    }

    private void TableRow(string line)
    {
        var cells = line.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray();
        if (cells.All(c => Regex.IsMatch(c, @"^:?-{3,}:?$"))) return; // a Markdown header separator
        if (_table is null)
        {
            _table = new Grid();
            _table.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _table.ColumnDefinitions.Add(new ColumnDefinition());
            Add(Card(new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 2, 0, 14), Child = _table,
            }, "Surface", "Border"));
        }
        int row = _table.RowDefinitions.Count;
        _table.RowDefinitions.Add(new RowDefinition());
        if (row > 0)
        {
            var rule = Live(new Border { BorderThickness = new Thickness(0, 1, 0, 0) }, Border.BorderBrushProperty, "Border");
            Grid.SetRow(rule, row);
            Grid.SetColumnSpan(rule, 2);
            _table.Children.Add(rule);
        }
        for (int c = 0; c < Math.Min(2, cells.Length); c++)
        {
            var cell = Text(cells[c]);
            cell.Margin = c == 0 ? new Thickness(16, 9, 24, 9) : new Thickness(0, 9, 16, 9);
            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, c);
            _table.Children.Add(cell);
        }
    }

    private void EndTable() => _table = null;

    // ---------------- Text with **bold**, *italic*, `keys` and [links](...) ----------------

    private static readonly Regex Inline = new(
        @"\*\*(?<b>.+?)\*\*|\*(?<i>[^*\s][^*]*?)\*|`(?<k>[^`]+)`|\[(?<lt>[^\]]+)\]\((?<lu>https?://[^)\s]+|#[\w-]+)\)");

    private TextBlock Text(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 22 };
        int pos = 0;
        foreach (Match m in Inline.Matches(text))
        {
            if (m.Index > pos) block.Inlines.Add(new Run(text[pos..m.Index]));
            if (m.Groups["b"].Success) block.Inlines.Add(new Bold(new Run(m.Groups["b"].Value)));
            else if (m.Groups["i"].Success) block.Inlines.Add(new Italic(new Run(m.Groups["i"].Value)));
            else if (m.Groups["k"].Success) block.Inlines.Add(KeyCap(m.Groups["k"].Value));
            else block.Inlines.Add(Link(m.Groups["lt"].Value, m.Groups["lu"].Value));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) block.Inlines.Add(new Run(text[pos..]));
        return block;
    }

    private Inline KeyCap(string key) => new InlineUIContainer(Card(new Border
    {
        BorderThickness = new Thickness(1, 1, 1, 2),
        CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 0, 6, 1), Margin = new Thickness(1, 0, 1, 0),
        Child = new TextBlock { Text = key, FontSize = 12, FontWeight = FontWeights.SemiBold },
    }, "Surface", "BorderStrong"))
    { BaselineAlignment = BaselineAlignment.Center };

    /// <summary>A link to a web page, or with "#id" to another part of Help.</summary>
    private Hyperlink Link(string text, string url)
    {
        var link = new Hyperlink(new Run(text));
        link.SetResourceReference(TextElement.ForegroundProperty, "AccentText");
        if (url.StartsWith('#'))
        {
            link.Click += (_, _) => GoTo(url[1..]);
            return link;
        }
        link.NavigateUri = new Uri(url);
        link.RequestNavigate += (_, e) => OpenUrl(e.Uri.AbsoluteUri);
        return link;
    }

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't open the web page", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // Colours are set as resource references, not copied, so the page changes with light and dark mode.
    private static T Live<T>(T element, DependencyProperty property, string key) where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    private static Border Card(Border border, string backgroundKey, string borderKey) =>
        Live(Live(border, Border.BackgroundProperty, backgroundKey), Border.BorderBrushProperty, borderKey);

    // ---------------- About ----------------

    private void AddAbout()
    {
        StartPart("About Guide Maker {#about}");
        string version = UpdateService.Format(UpdateService.CurrentVersion);

        var card = new Grid();
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        card.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new Image { Source = LargestIcon(), Width = 48, Height = 48, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        card.Children.Add(icon);

        var details = new StackPanel();
        Grid.SetColumn(details, 1);
        details.Children.Add(new TextBlock { Text = "Guide Maker", FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 18, FontWeight = FontWeights.SemiBold });
        details.Children.Add(Live(new TextBlock { Text = $"Version {version}", Margin = new Thickness(0, 2, 0, 12) }, TextBlock.ForegroundProperty, "Muted"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var check = new Button { Content = "Check for updates...", Style = (Style)FindResource("ToolButton") };
        check.Click += CheckUpdates_Click;
        var notes = new Button { Content = "Release notes", Style = (Style)FindResource("LinkButton"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        notes.Click += (_, _) => OpenUrl(UpdateService.ReleasesPage);
        buttons.Children.Add(check);
        buttons.Children.Add(notes);
        details.Children.Add(buttons);
        card.Children.Add(details);

        Add(Card(new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 2, 0, 14),
            Child = card,
        }, "Surface", "Border"));
        var credits = Text($"Guide Maker's code and releases are on GitHub at [github.com/{UpdateService.Repository}]({UpdateService.RepositoryPage}). " +
                           "PDFs are made with PDFsharp-MigraDoc, used under the MIT licence.");
        credits.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Add(credits);
    }

    private static ImageSource? LargestIcon()
    {
        try
        {
            var decoder = BitmapDecoder.Create(new Uri("pack://application:,,,/GuideMaker;component/Assets/GuideMaker.ico"),
                BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            return decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        }
        catch { return null; }
    }
}
