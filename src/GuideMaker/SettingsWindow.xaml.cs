using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GuideMaker.Settings;
using GuideMaker.Ui;
using GuideMaker.Updates;
using Microsoft.Win32;

namespace GuideMaker;

/// <summary>Edits a copy of the settings; the caller saves <see cref="Result"/> if the user clicks Save.</summary>
public partial class SettingsWindow : Window
{
    /// <summary>An entry in the click highlight list.</summary>
    public sealed record HighlightChoice(string Name, string Value)
    {
        public Brush Swatch => Value == AppSettings.NoHighlight
            ? Brushes.Transparent
            : new SolidColorBrush((Color)ColorConverter.ConvertFromString(Value));
        public double SwatchStroke => Value == AppSettings.NoHighlight ? 1 : 0;
    }

    public static readonly HighlightChoice[] Highlights =
    {
        new("Orange", AppSettings.DefaultHighlight),
        new("Red", "#E53935"),
        new("Blue", "#1E88E5"),
        new("Green", "#2E9E44"),
        new("Purple", "#8E44AD"),
        new("No highlight", AppSettings.NoHighlight),
    };

    private readonly AppSettings _settings;
    private readonly string? _exePath;
    private readonly Appearance _appearanceBefore;

    public AppSettings Result => _settings;

    public SettingsWindow(AppSettings current, string? exePath)
    {
        InitializeComponent();
        TitleBar.Follow(this, "WindowBg");
        _settings = current.Clone();
        _exePath = exePath;
        _appearanceBefore = Theme.Choice;
        // Light or dark mode shows straight away so you can see it; Cancel (or closing the window) puts it back.
        Closed += (_, _) => { if (DialogResult != true) Theme.Use(_appearanceBefore); };
        AppearanceHint.Text = "\"Use the Windows setting\" follows Windows (Settings > Personalization > Colors), which is set to " +
                              (Theme.WindowsUsesDarkMode() ? "dark" : "light") +
                              " right now. Guides you copy or export always have a white background.";
        HighlightBox.ItemsSource = Highlights;
        ShowValues(_settings);
        UpdateAssociation();
        SettingsFileText.Text = $"Settings are saved for your Windows account in {AppSettings.FilePath}";
        VersionText.Text = $"Guide Maker {UpdateService.Format(UpdateService.CurrentVersion)}";
        LastCheckText.Text = (current.LastUpdateCheck is { } t ? $"Last checked for updates {When(t.ToLocalTime())}. " : "") +
                             "To check now, click the ? button on the toolbar, then Check for updates.";
    }

    private static string When(DateTimeOffset t)
    {
        var day = t.Date;
        if (day == DateTime.Today) return $"today at {t:t}";
        if (day == DateTime.Today.AddDays(-1)) return $"yesterday at {t:t}";
        return $"on {t:d MMMM yyyy}";
    }

    private void ShowValues(AppSettings s)
    {
        AppearanceBox.SelectedIndex = (int)s.Appearance;
        GuideFolderBox.Text = s.GuideFolder ?? "";
        ExportFolderBox.Text = s.ExportFolder ?? "";
        ReopenBox.IsChecked = s.ReopenLastGuide;
        CaptureBox.SelectedIndex = s.CaptureFullScreen ? 1 : 0;
        WebPageBox.IsChecked = s.WebPageOnly;
        MinimizeBox.IsChecked = s.MinimizeWhileRecording;
        HighlightBox.SelectedItem = Highlights.FirstOrDefault(h => string.Equals(h.Value, s.HighlightColor, StringComparison.OrdinalIgnoreCase))
                                    ?? Highlights[0];
        PageSizeBox.SelectedIndex = s.PdfA4 ? 1 : 0;
        FooterBox.Text = s.PdfFooter ?? "";
        AfterExportBox.SelectedIndex = (int)s.AfterExport;
        UpdatesBox.IsChecked = s.CheckForUpdates;
    }

    private void ReadValues(AppSettings s)
    {
        s.Appearance = SelectedAppearance;
        s.GuideFolder = Clean(GuideFolderBox.Text);
        s.ExportFolder = Clean(ExportFolderBox.Text);
        s.ReopenLastGuide = ReopenBox.IsChecked == true;
        s.CaptureFullScreen = CaptureBox.SelectedIndex == 1;
        s.WebPageOnly = WebPageBox.IsChecked == true;
        s.MinimizeWhileRecording = MinimizeBox.IsChecked == true;
        s.HighlightColor = (HighlightBox.SelectedItem as HighlightChoice)?.Value ?? AppSettings.DefaultHighlight;
        s.PdfA4 = PageSizeBox.SelectedIndex == 1;
        s.PdfFooter = string.IsNullOrWhiteSpace(FooterBox.Text) ? null : FooterBox.Text.Trim();
        s.AfterExport = (AfterExport)Math.Max(0, AfterExportBox.SelectedIndex);
        s.CheckForUpdates = UpdatesBox.IsChecked == true;
    }

    private Appearance SelectedAppearance => (Appearance)Math.Max(0, AppearanceBox.SelectedIndex);

    private void Appearance_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsInitialized) Theme.Use(SelectedAppearance);
    }

    private static string? Clean(string text)
    {
        string t = text.Trim().Trim('"');
        return t.Length == 0 ? null : t;
    }

    // ---------------- Folders ----------------

    private void BrowseGuideFolder_Click(object sender, RoutedEventArgs e) => Browse(GuideFolderBox, "Choose the folder for your guides");
    private void BrowseExportFolder_Click(object sender, RoutedEventArgs e) => Browse(ExportFolderBox, "Choose the folder for PDFs and web pages");
    private void ClearGuideFolder_Click(object sender, RoutedEventArgs e) => GuideFolderBox.Clear();
    private void ClearExportFolder_Click(object sender, RoutedEventArgs e) => ExportFolderBox.Clear();

    private void Browse(TextBox box, string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (AppSettings.Usable(Clean(box.Text)) is { } current) dlg.InitialDirectory = current;
        else if (AppSettings.Usable(Clean(GuideFolderBox.Text)) is { } guides) dlg.InitialDirectory = guides;
        if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
    }

    // ---------------- .guide files ----------------

    private void UpdateAssociation()
    {
        string? registered = null;
        try { registered = FileAssociation.RegisteredExe(); } catch { /* treat as not set up */ }
        bool canRegister = _exePath is not null && File.Exists(_exePath);
        AssociationButton.IsEnabled = canRegister;

        if (registered is not null && _exePath is not null && string.Equals(registered, _exePath, StringComparison.OrdinalIgnoreCase))
        {
            AssociationText.Text = "Done: double-clicking a .guide file opens this copy of Guide Maker. " +
                                   "If Windows still asks which app to use, pick Guide Maker and tick \"Always\".";
            AssociationButton.Content = "Set up again";
        }
        else if (registered is not null)
        {
            AssociationText.Text = $".guide files open with another copy of Guide Maker ({registered}). Click Set up to use this copy ({_exePath}).";
            AssociationButton.Content = "Set up";
        }
        else
        {
            AssociationText.Text = "So you don't have to use \"Open with\" every time. Also gives .guide files the Guide Maker icon. Only affects your Windows account.";
            AssociationButton.Content = "Set up";
        }
    }

    private void Associate_Click(object sender, RoutedEventArgs e)
    {
        if (_exePath is null) return;
        try
        {
            FileAssociation.Register(_exePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not set up .guide files", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        UpdateAssociation();
    }

    // ---------------- Save / reset ----------------

    private void Reset_Click(object sender, RoutedEventArgs e) => ShowValues(new AppSettings());

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (box, name) in new[] { (GuideFolderBox, "guide folder"), (ExportFolderBox, "export folder") })
        {
            string? folder = Clean(box.Text);
            if (folder is null || AppSettings.Usable(folder) is not null) continue;
            if (!Path.IsPathFullyQualified(folder))
            {
                MessageBox.Show(this, $"The {name} needs to be a full path, such as C:\\Guides or \\\\server\\share\\Guides.",
                    "Settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
            var answer = MessageBox.Show(this,
                $"The {name} \"{folder}\" doesn't exist, or can't be reached right now.\n\nCreate it?\n\n" +
                "Yes: create it now.   No: keep it anyway (for a network drive that isn't connected).",
                "Settings", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) { box.Focus(); return; }
            if (answer == MessageBoxResult.Yes)
            {
                try { Directory.CreateDirectory(folder); }
                catch (Exception ex)
                {
                    MessageBox.Show(this, ex.Message, "Could not create the folder", MessageBoxButton.OK, MessageBoxImage.Error);
                    box.Focus();
                    return;
                }
            }
        }
        ReadValues(_settings);
        DialogResult = true;
    }
}
