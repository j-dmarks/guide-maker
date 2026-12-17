using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using GuideMaker.Capture;
using GuideMaker.Export;
using GuideMaker.Models;
using GuideMaker.Settings;
using GuideMaker.Ui;
using GuideMaker.Updates;
using Microsoft.Win32;

namespace GuideMaker;

public partial class MainWindow : Window
{
    private Guide _guide = null!;
    private readonly Recorder _recorder;
    private RecordingBar? _bar;
    private AppSettings _settings = AppSettings.Load();
    private bool _ready; // false while the toolbar is being set up, so that doesn't count as the user changing it

    public MainWindow()
    {
        Theme.Use(_settings.Appearance); // before the window is built, so it opens in the right colours
        InitializeComponent();
        TitleBar.Follow(this, "Surface");
        _recorder = new Recorder(Dispatcher);
        _recorder.StepCaptured += _ => UpdateBar();
        ShowRecordingChoices();
        _ready = true;
        LoadGuide(new Guide());

        // Open a .guide file passed on the command line (e.g. double-clicked in Explorer),
        // otherwise the last guide if that setting is on.
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1])) OpenFile(args[1]);
        else if (_settings.ReopenLastGuide && _settings.LastGuidePath is { } last && File.Exists(last)) OpenFile(last);

        // Once the window is up, so it doesn't slow down starting.
        ContentRendered += async (_, _) => await StartupUpdateCheckAsync();
        ContentRendered += (_, _) => Task.Run(() => WorkFolders.CleanUp(WorkFolders.KeepClosedFor));
    }

    // ---------------- Help and updates ----------------

    private ReleaseInfo? _bannerRelease;
    private bool _bannerInstalled;
    private bool _startupCheckDone;
    private bool _restartAfterClose;

    private void Help_Click(object sender, RoutedEventArgs e) => HelpWindow.ShowHelp();
    private void Shortcuts_Click(object sender, RoutedEventArgs e) => HelpWindow.ShowHelp("shortcuts");
    private void About_Click(object sender, RoutedEventArgs e) => HelpWindow.ShowHelp("about");
    private void CheckUpdates_Click(object sender, RoutedEventArgs e) => CheckForUpdates();
    private void ReleaseNotes_Click(object sender, RoutedEventArgs e) => OpenUrl(UpdateService.ReleasesPage);

    private void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't open the web page", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>At most once a day (setting on by default): ask GitHub for a newer version and say so in a bar.</summary>
    private async Task StartupUpdateCheckAsync()
    {
        if (_startupCheckDone) return;
        _startupCheckDone = true;
        _ = Task.Run(() =>
        {
            UpdateService.CleanUp();                    // the old exe left behind by an earlier update
            UpdateService.RemoveOldUnpackedVersions();  // and the folder it unpacked itself into
        });
        if (!_settings.CheckForUpdates) return;
        if (_settings.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(20)) return;
        try
        {
            var latest = await UpdateService.GetLatestAsync();
            _settings.LastUpdateCheck = DateTimeOffset.Now;
            _settings.Save();
            if (latest is not null && UpdateService.IsNewer(latest)) ShowAvailableBanner(latest);
        }
        catch { /* offline, or GitHub is busy: try again next time */ }
    }

    /// <summary>Opens the update window: checks GitHub, or shows a release the startup check already found.</summary>
    public void CheckForUpdates(Window? owner = null, ReleaseInfo? known = null)
    {
        if (_recorder.IsRecording) return;
        var dlg = new UpdateWindow(known) { Owner = owner ?? this };
        dlg.ShowDialog();
        if (dlg.Checked)
        {
            _settings.LastUpdateCheck = DateTimeOffset.Now;
            _settings.Save();
        }
        if (dlg.Installed is { } installed) ShowInstalledBanner(installed);
        else if (dlg.Available is { } available) ShowAvailableBanner(available);
        else if (dlg.Checked) UpdateBanner.Visibility = Visibility.Collapsed; // up to date
        if (dlg.RestartRequested) RestartIntoNewVersion();
    }

    private void ShowAvailableBanner(ReleaseInfo release)
    {
        _bannerRelease = release;
        _bannerInstalled = false;
        BannerText.Text = $"Guide Maker {UpdateService.Format(release.Version)} is available. " +
                          $"You have {UpdateService.Format(UpdateService.CurrentVersion)}.";
        BannerButton.Content = "Update...";
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void ShowInstalledBanner(ReleaseInfo release)
    {
        _bannerRelease = release;
        _bannerInstalled = true;
        BannerText.Text = $"Guide Maker {UpdateService.Format(release.Version)} is installed. Restart Guide Maker to start using it.";
        BannerButton.Content = "Restart now";
        UpdateBanner.Visibility = Visibility.Visible;
    }

    private void BannerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_bannerInstalled) RestartIntoNewVersion();
        else CheckForUpdates(known: _bannerRelease);
    }

    private void HideBanner_Click(object sender, RoutedEventArgs e) => UpdateBanner.Visibility = Visibility.Collapsed;

    /// <summary>
    /// Closes as usual (asking to save changes first) and starts the newly installed exe, which reopens the
    /// guide if it has been saved.
    /// </summary>
    private void RestartIntoNewVersion()
    {
        if (UpdateService.InstallTarget is null) return;
        _restartAfterClose = true;
        Close();
    }

    private void StartNewVersion()
    {
        if (UpdateService.InstallTarget is not { } exe) return;
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! };
            if (_guide.FilePath is { } path && File.Exists(path)) start.ArgumentList.Add(path);
            Process.Start(start);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"The new version is installed, but it couldn't be started: {ex.Message}\n\nOpen Guide Maker again to use it.",
                "Guide Maker", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- Toolbar ----------------

    private double _toolbarFullWidth;

    /// <summary>
    /// When the window is too narrow for the whole toolbar, New / Open / Save / Copy for web email show
    /// just their icons (their tooltips still say what they do) instead of overlapping the buttons on the right.
    /// </summary>
    private void Toolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var labels = Toolbar.Children.OfType<Button>()
            .Select(b => b.Content).OfType<StackPanel>()
            .SelectMany(p => p.Children.OfType<TextBlock>().Where(t => "label".Equals(t.Tag)).Select(t => (Panel: p, Label: t)))
            .ToList();
        if (_toolbarFullWidth == 0)
        {
            if (labels.Any(x => x.Label.Visibility != Visibility.Visible)) return;
            _toolbarFullWidth = Toolbar.Children.OfType<FrameworkElement>().Sum(c => c.DesiredSize.Width);
        }
        bool compact = Toolbar.ActualWidth < _toolbarFullWidth + 4;
        foreach (var (panel, label) in labels)
        {
            label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            if (panel.Children[0] is TextBlock glyph) glyph.Margin = compact ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        }
    }

    // ---------------- Settings ----------------

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        if (_recorder.IsRecording) return;
        var dlg = new SettingsWindow(_settings, Environment.ProcessPath) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        _settings = dlg.Result;
        Theme.Use(_settings.Appearance);
        ShowRecordingChoices();
        SetStatus(_settings.Save() ? "Settings saved." : $"Settings changed, but they could not be saved to {AppSettings.FilePath}.");
    }

    /// <summary>Puts the saved capture choices on the toolbar.</summary>
    private void ShowRecordingChoices()
    {
        bool was = _ready;
        _ready = false;
        CaptureModeBox.SelectedIndex = _settings.CaptureFullScreen ? 1 : 0;
        PageOnlyBox.IsChecked = _settings.WebPageOnly;
        PageOnlyBox.IsEnabled = CaptureModeBox.SelectedIndex == 0;
        _ready = was;
    }

    private void PageOnly_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.WebPageOnly = PageOnlyBox.IsChecked == true;
        _settings.Save();
    }

    private void RememberGuide(string path)
    {
        _settings.LastGuidePath = path;
        _settings.Save();
    }

    /// <summary>Folder the Save and Open dialogs start in, or null to let Windows choose.</summary>
    private string? GuideFolder() => AppSettings.Usable(_settings.GuideFolder);

    /// <summary>Folder of the open guide if it has been saved, otherwise the guide folder.</summary>
    private string? CurrentGuideFolder() =>
        AppSettings.Usable(_guide.FilePath is { } f ? Path.GetDirectoryName(f) : null) ?? GuideFolder();

    /// <summary>Folder the export dialogs start in.</summary>
    private string? ExportFolder() => AppSettings.Usable(_settings.ExportFolder) ?? CurrentGuideFolder();

    private void LoadGuide(Guide guide)
    {
        var previous = _guide;
        if (previous is not null) previous.Steps.CollectionChanged -= Steps_CollectionChanged;
        _guide = guide;
        _guide.Steps.CollectionChanged += Steps_CollectionChanged;
        _guide.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Guide.IsDirty)) UpdateTitle(); };
        foreach (var s in _guide.Steps) s.PropertyChanged += Step_PropertyChanged;
        DataContext = _guide;
        UpdateEmptyState();
        UpdateTitle();
        if (previous is not null && previous != guide) previous.Dispose();
    }

    private void Steps_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (Step s in e.NewItems) s.PropertyChanged += Step_PropertyChanged;
        UpdateEmptyState();
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems is [Step added])
            ScrollToLater(added);
    }

    private Step? _scrollTarget;
    private bool _scrollTargetToTop;

    /// <summary>
    /// Scrolls the list to <paramref name="step"/> once the list has caught up with the change. Never straight away
    /// from a CollectionChanged handler: it can run before the list's own handler, and ScrollIntoView lays the list
    /// out, which then finds more items than it has been told about and throws "An ItemsControl is inconsistent
    /// with its items source" (seen when two items were added in a row). If it's called again before then, only
    /// the last call counts. <paramref name="toTop"/> puts the item at the top of the list rather than just in view.
    /// </summary>
    private void ScrollToLater(Step step, bool toTop = false)
    {
        bool queued = _scrollTarget is not null;
        _scrollTarget = step;
        _scrollTargetToTop = toTop;
        if (queued) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var target = _scrollTarget;
            bool top = _scrollTargetToTop;
            _scrollTarget = null;
            if (target is null || !_guide.Steps.Contains(target)) return;
            if (top) StepsList.ScrollIntoView(_guide.Steps[^1]); // from below, so the target ends up at the top
            StepsList.ScrollIntoView(target);
        });
    }

    private void Step_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Step.Description) or nameof(Step.RichText) or nameof(Step.Level) or nameof(Step.IsTip) or nameof(Step.Side)
            && sender is Step { IsPending: false }) _guide.IsDirty = true;
    }

    private void UpdateEmptyState()
    {
        EmptyState.Visibility = _guide.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // "2 sections · 14 steps" under the title.
        int steps = _guide.StepCount;
        int sections = _guide.Steps.Count(s => s.Kind == StepKind.Heading);
        var parts = new List<string>();
        if (sections > 0) parts.Add(sections == 1 ? "1 section" : $"{sections} sections");
        parts.Add(steps == 1 ? "1 step" : $"{steps} steps");
        SummaryText.Text = _guide.Steps.Count == 0 ? "No steps yet" : string.Join("  ·  ", parts);
    }

    private void UpdateTitle()
    {
        string name = _guide.FilePath is null ? "Untitled" : Path.GetFileNameWithoutExtension(_guide.FilePath);
        Title = $"{name}{(_guide.IsDirty ? " *" : "")} - Guide Maker";
    }

    private void SetStatus(string text) => StatusText.Text = text;

    // ---------------- Recording ----------------

    private void Record_Click(object sender, RoutedEventArgs e) => StartRecording(null);

    /// <summary>Where a recording that starts at <paramref name="index"/> puts its steps, for the status bar.</summary>
    private string WhereText(int index)
    {
        if (index <= 0) return "at the top of the guide";
        var before = _guide.Steps[Math.Min(index, _guide.Steps.Count) - 1];
        return before.Kind switch
        {
            StepKind.Heading => $"under \"{OneLine(before.Description)}\"",
            StepKind.Step => $"after step {before.Number}",
            _ => before.IsTip ? "after the tip" : "after the text",
        };
    }

    private static string OneLine(string text)
    {
        string t = string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        return t.Length > 50 ? t[..47] + "..." : t;
    }

    /// <summary>Starts recording. New steps go at the end, or at <paramref name="insertAt"/> (0 is the top), one after another.</summary>
    private void StartRecording(int? insertAt)
    {
        if (_recorder.IsRecording) return;
        if (insertAt >= _guide.Steps.Count) insertAt = null;
        _recordingWhere = insertAt is { } at ? WhereText(at) : null;
        _recorder.Mode = CaptureModeBox.SelectedIndex == 1 ? Capture.CaptureMode.FullScreen : Capture.CaptureMode.ActiveWindow;
        _recorder.PageOnly = PageOnlyBox.IsChecked == true;
        _recorder.HighlightColor = _settings.Highlight();
        try
        {
            _recorder.Start(_guide, insertAt);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not start recording", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        bool hotKey = RegisterStopHotKey();
        _bar = new RecordingBar();
        _bar.PauseToggled += (_, _) => { _recorder.IsPaused = !_recorder.IsPaused; UpdateBar(); };
        _bar.StopRequested += (_, _) => StopRecording();
        _bar.Closed += Bar_Closed;
        _bar.ShowStopShortcut(hotKey ? StopHotKeyText : null);
        _bar.Show();
        UpdateBar();
        if (_settings.MinimizeWhileRecording) WindowState = WindowState.Minimized;
        SetStatus((_recordingWhere is null
            ? "Recording... every click in another application becomes a step."
            : $"Recording... every click in another application becomes a step, added {_recordingWhere}.")
            + (hotKey ? $" Press {StopHotKeyText} to stop." : ""));
    }

    /// <summary>
    /// The recording bar was closed some other way than its Stop button (Alt+F4 while it had focus, or Close
    /// from the taskbar): stop recording too, or it would carry on with nothing on screen to show it.
    /// </summary>
    private void Bar_Closed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _bar)) return; // StopRecording closing it, or an older bar
        _bar = null;
        if (_recorder.IsRecording) StopRecording();
    }

    // A keyboard shortcut that stops recording from any application, while recording.
    private const int StopHotKeyId = 0x4753;
    private const uint VK_F10 = 0x79;
    private const string StopHotKeyText = "Ctrl+Shift+F10";
    private HwndSource? _hotKeySource;

    /// <summary>Registers the stop shortcut; false if Windows refused (another app already uses it).</summary>
    private bool RegisterStopHotKey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        if (_hotKeySource is null)
        {
            _hotKeySource = HwndSource.FromHwnd(hwnd);
            _hotKeySource?.AddHook(HotKeyHook);
        }
        return Native.RegisterHotKey(hwnd, StopHotKeyId, Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_NOREPEAT, VK_F10);
    }

    private void UnregisterStopHotKey()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.UnregisterHotKey(hwnd, StopHotKeyId);
    }

    private IntPtr HotKeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == StopHotKeyId)
        {
            handled = true;
            if (_recorder.IsRecording) StopRecording();
        }
        return IntPtr.Zero;
    }

    /// <summary>Where the current recording is adding its steps, when it isn't at the end.</summary>
    private string? _recordingWhere;

    private void CaptureMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PageOnlyBox is not null) PageOnlyBox.IsEnabled = CaptureModeBox.SelectedIndex == 0; // full screen means everything
        if (!_ready) return;
        _settings.CaptureFullScreen = CaptureModeBox.SelectedIndex == 1;
        _settings.Save();
    }

    private void UpdateBar() => _bar?.SetState(_recorder.IsPaused, _guide.StepCount);

    private void StopRecording()
    {
        _recorder.Stop();
        UnregisterStopHotKey();
        _bar?.Close();
        _bar = null;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        int added = _recorder.RecordedCount;
        SetStatus(_recordingWhere is null
            ? $"Recording stopped. {_guide.StepCount} steps. Edit descriptions, then Copy all or Export."
            : $"Recording stopped. Added {added} step{(added == 1 ? "" : "s")} {_recordingWhere}. Edit descriptions, then Copy all or Export.");
        _recordingWhere = null;
    }

    // ---------------- Step editing ----------------

    private static Step? StepOf(object sender) => (sender as FrameworkElement)?.DataContext as Step;

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s) return;
        int i = _guide.Steps.IndexOf(s);
        if (i > 0) _guide.Steps.Move(i, i - 1);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s) return;
        int i = _guide.Steps.IndexOf(s);
        if (i >= 0 && i < _guide.Steps.Count - 1) _guide.Steps.Move(i, i + 1);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } s) _guide.Steps.Remove(s);
    }

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || StepOf(sender) is not { } s) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        void Add(string header, string glyph, StepKind kind, bool below, int level = 1, bool tip = false)
        {
            var item = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph } };
            item.Click += (_, _) => InsertItem(kind, _guide.Steps.IndexOf(s) + (below ? 1 : 0), level, tip);
            menu.Items.Add(item);
        }
        Add("Section heading below", "\uE8D2", StepKind.Heading, below: true);
        Add("Sub-section heading below", "\uE290", StepKind.Heading, below: true, level: 2);
        Add("Text below", "\uE70B", StepKind.Note, below: true);
        Add("Tip below", "\uE82F", StepKind.Note, below: true, tip: true);
        Add("Numbered step without a screenshot below", "\uE9D5", StepKind.Step, below: true);
        menu.Items.Add(new Separator());
        Add("Section heading above", "\uE8D2", StepKind.Heading, below: false);
        Add("Sub-section heading above", "\uE290", StepKind.Heading, below: false, level: 2);
        Add("Text above", "\uE70B", StepKind.Note, below: false);
        Add("Tip above", "\uE82F", StepKind.Note, below: false, tip: true);

        // Screenshots from the clipboard or picture files, and recording from here.
        menu.Items.Add(new Separator());
        bool canPaste = PastedScreenshots.HasPictures(SafeClipboard());
        void Action(string header, string glyph, Action click, bool enabled = true, string? gesture = null, string? tip = null)
        {
            var item = new MenuItem { Header = header, Icon = new TextBlock { Text = glyph }, IsEnabled = enabled, InputGestureText = gesture ?? "" };
            if (tip is not null) { item.ToolTip = tip; ToolTipService.SetShowOnDisabled(item, true); }
            item.Click += (_, _) => click();
            menu.Items.Add(item);
        }
        string pasteTip = "Copy a screenshot first: press Windows+Shift+S and drag across what you want, or press Print Screen. " +
                          "Picture files copied in File Explorer work too.";
        if (s is { IsHeading: false, ImagePath: null, IsPending: false })
        {
            string what = s.IsStep ? "step" : s.IsTipNote ? "tip" : "text";
            Action($"Add the copied screenshot to this {what}", "\uE77F", () => PasteScreenshots(SafeClipboard(), s), canPaste, "Ctrl+V", canPaste ? null : pasteTip);
            Action($"Add a picture file to this {what}...", "\uEB9F", () => ChoosePicture(s));
        }
        else
            Action("Copied screenshot as a step below", "\uE77F", () => PasteScreenshots(SafeClipboard(), s, intoStep: false), canPaste, "Ctrl+V", canPaste ? null : pasteTip);
        Action("Picture files as steps below...", "\uEB9F", () => AddPictureFiles(_guide.Steps.IndexOf(s) + 1));
        menu.Items.Add(new Separator());
        Action("Record new steps below", "\uE7C8", () => StartRecording(_guide.Steps.IndexOf(s) + 1),
            tip: "Start recording, and put the new steps after this one, instead of at the end of the guide");
        Action("Record new steps above", "\uE7C8", () => StartRecording(_guide.Steps.IndexOf(s)),
            tip: "Start recording, and put the new steps before this one");
        menu.IsOpen = true;
    }

    /// <summary>Opens a button's drop-down menu (its ContextMenu) under it.</summary>
    private void DropDown_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void AddHeading_Click(object sender, RoutedEventArgs e) => InsertItem(StepKind.Heading, _guide.Steps.Count);

    private void AddSubsection_Click(object sender, RoutedEventArgs e) => InsertItem(StepKind.Heading, _guide.Steps.Count, level: 2);

    private void AddNote_Click(object sender, RoutedEventArgs e) => InsertItem(StepKind.Note, _guide.Steps.Count);

    private void AddTip_Click(object sender, RoutedEventArgs e) => InsertItem(StepKind.Note, _guide.Steps.Count, tip: true);

    // ---------------- Pasted and dropped screenshots ----------------

    /// <summary>The clipboard's contents, or null if another program has it open right now.</summary>
    private static IDataObject? SafeClipboard()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try { return Clipboard.GetDataObject(); }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
        }
        return null;
    }

    /// <summary>
    /// Pastes the pictures in <paramref name="data"/>. With <paramref name="intoStep"/>, a target step that has no
    /// screenshot gets the (first) picture; the rest become new steps after the target, or at the end of the guide
    /// when there's no target. Returns false if there was no picture.
    /// </summary>
    private bool PasteScreenshots(IDataObject? data, Step? target, bool intoStep = true)
    {
        if (_recorder.IsRecording || !PastedScreenshots.HasPictures(data)) return false;
        List<string> paths;
        try
        {
            var files = PastedScreenshots.PictureFiles(data!);
            paths = files.Count > 0 ? SavePictureFiles(files) : PastedScreenshots.Save(data!, _guide);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not paste the picture", MessageBoxButton.OK, MessageBoxImage.Error);
            return true;
        }
        if (paths.Count == 0) return true;

        if (intoStep && target is { IsHeading: false, ImagePath: null, IsPending: false } && _guide.Steps.Contains(target))
        {
            SetScreenshot(target, paths[0]);
            paths.RemoveAt(0);
            SetStatus($"{Capital(NameOf(target))} now has the pasted screenshot." +
                      (target.IsStep ? "" : " To put the text beside it, click the picture position button."));
            if (paths.Count == 0) return true;
        }
        int index = target is not null && _guide.Steps.IndexOf(target) is >= 0 and var i ? i + 1 : _guide.Steps.Count;
        AddPictureSteps(paths, index, "Pasted");
        return true;
    }

    /// <summary>Copies picture files into the guide, in file-name order (as File Explorer lists them).</summary>
    private List<string> SavePictureFiles(IEnumerable<string> files)
    {
        var paths = new List<string>();
        var failed = new List<string>();
        foreach (var file in files.OrderBy(f => Path.GetFileName(f), Comparer<string>.Create(Native.StrCmpLogicalW)))
        {
            try { paths.Add(PastedScreenshots.SaveFile(file, _guide)); }
            catch { failed.Add(Path.GetFileName(file)); }
        }
        if (failed.Count > 0)
            MessageBox.Show(this, "These pictures couldn't be opened:\n\n" + string.Join("\n", failed), "Some pictures were skipped",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        return paths;
    }

    /// <summary>Adds a numbered step for each picture, starting at <paramref name="index"/>, and puts the cursor in the first one's text.</summary>
    private void AddPictureSteps(IReadOnlyList<string> paths, int index, string how)
    {
        if (paths.Count == 0) return;
        index = Math.Clamp(index, 0, _guide.Steps.Count);
        Step? first = null;
        foreach (string path in paths)
        {
            var step = new Step { Kind = StepKind.Step, Description = "Describe this step.", ImagePath = path };
            _guide.Steps.Insert(index++, step);
            first ??= step;
        }
        StepsList.SelectedItem = first;
        FocusDescription(first!);
        SetStatus(paths.Count == 1
            ? $"{how} screenshot added as step {first!.Number}. Type what to do in this step."
            : $"{how} {paths.Count} screenshots as steps {first!.Number} to {first.Number + paths.Count - 1}. Type what to do in each one.");
    }

    private void AddPictureFiles(int index)
    {
        if (_recorder.IsRecording) return;
        var dlg = new OpenFileDialog { Title = "Choose pictures to add as steps", Filter = PastedScreenshots.FileFilter, Multiselect = true };
        if (CurrentGuideFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        AddPictureSteps(SavePictureFiles(dlg.FileNames), index, "Added");
    }

    /// <summary>Gives a step a new screenshot, replacing any it had (and its crop and click highlight).</summary>
    private void SetScreenshot(Step step, string? path)
    {
        string? old = step.ImagePath, oldOriginal = step.OriginalImagePath;
        step.HighlightRect = null;
        step.CropRect = null;
        step.OriginalImagePath = null;
        step.ImagePath = path;
        _guide.IsDirty = true;
        // Old copies in this guide's temporary folder aren't used any more.
        foreach (var f in new[] { old, oldOriginal })
            if (f is not null && f != path && f.StartsWith(_guide.WorkFolder, StringComparison.OrdinalIgnoreCase)
                && !_guide.Steps.Any(s => s != step && (s.ImagePath == f || s.OriginalImagePath == f)))
                try { File.Delete(f); } catch { /* not important */ }
    }

    private void AddScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button) return;
        bool canPaste = PastedScreenshots.HasPictures(SafeClipboard());
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Top };
        var paste = new MenuItem { Header = "Paste the copied screenshot", InputGestureText = "Ctrl+V", Icon = new TextBlock { Text = "\uE77F" }, IsEnabled = canPaste };
        if (!canPaste)
        {
            paste.ToolTip = "Copy a screenshot first: press Windows+Shift+S and drag across what you want, or press Print Screen.";
            ToolTipService.SetShowOnDisabled(paste, true);
        }
        paste.Click += (_, _) => PasteScreenshots(SafeClipboard(), null);
        var files = new MenuItem { Header = "Picture files...", Icon = new TextBlock { Text = "\uEB9F" } };
        files.Click += (_, _) => AddPictureFiles(_guide.Steps.Count);
        menu.Items.Add(paste);
        menu.Items.Add(files);
        menu.IsOpen = true;
    }

    /// <summary>"step 3", "the tip" or "the text", for messages.</summary>
    private static string NameOf(Step step) => step.Kind switch
    {
        StepKind.Step => $"step {step.Number}",
        _ when step.IsTipNote => "the tip",
        _ => "the text",
    };

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpper(text[0]) + text[1..];

    /// <summary>Gives an item a picture file as its screenshot.</summary>
    private void ChoosePicture(Step step)
    {
        var dlg = new OpenFileDialog { Title = $"Choose a picture for {NameOf(step)}", Filter = PastedScreenshots.FileFilter };
        if (CurrentGuideFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            SetScreenshot(step, PastedScreenshots.SaveFile(dlg.FileName, _guide));
            SetStatus($"{Capital(NameOf(step))} now has the picture.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not open the picture", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Where the screenshot goes: under the text, or beside it.

    private static readonly (ImageSide Side, string Header, string Glyph, bool Mirror)[] Sides =
    [
        (ImageSide.Below, "Picture below the text", "\uE745", false),
        (ImageSide.Left, "Picture on the left, text beside it", "\uE746", false),
        (ImageSide.Right, "Picture on the right, text beside it", "\uE746", true),
    ];

    /// <summary>Menu items for choosing where the screenshot goes, with the current choice ticked.</summary>
    private IEnumerable<MenuItem> SideItems(Step step)
    {
        foreach (var (side, header, glyph, mirror) in Sides)
        {
            var icon = new TextBlock { Text = glyph };
            if (mirror) { icon.RenderTransformOrigin = new Point(0.5, 0.5); icon.RenderTransform = new ScaleTransform(-1, 1); }
            bool current = step.Side == side || side == ImageSide.Below && step.Side == ImageSide.Auto;
            var item = new MenuItem { Header = header, Icon = icon, IsChecked = current, Tag = "side" };
            item.Click += (_, _) => SetSide(step, side);
            yield return item;
        }
    }

    private void SetSide(Step step, ImageSide side)
    {
        // Choosing "below" for a screenshot that was already below changes nothing you can see, except in a handbook,
        // which then stops putting it beside the text.
        step.Side = side;
        SetStatus(side switch
        {
            ImageSide.Left => $"The picture in {NameOf(step)} is now on the left, with the text beside it.",
            ImageSide.Right => $"The picture in {NameOf(step)} is now on the right, with the text beside it.",
            _ => $"The picture in {NameOf(step)} is now below the text.",
        });
    }

    private void PictureSide_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || StepOf(sender) is not { } step) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        foreach (var item in SideItems(step)) menu.Items.Add(item);
        menu.IsOpen = true;
    }

    // The screenshot's right-click menu.

    private void ScreenshotMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        if (menu.Items.OfType<MenuItem>().FirstOrDefault(m => (string?)m.Tag == "paste") is { } paste)
            paste.IsEnabled = PastedScreenshots.HasPictures(SafeClipboard());
        // The position choices, built fresh so the tick shows the current one.
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(m => (string?)m.Tag == "side").ToList()) menu.Items.Remove(old);
        if (menu.DataContext is Step step)
        {
            // Just above the separator before "Remove screenshot".
            int at = menu.Items.IndexOf(menu.Items.OfType<Separator>().Last());
            menu.Items.Insert(at++, new Separator { Tag = "side" });
            foreach (var item in SideItems(step)) menu.Items.Insert(at++, item);
        }
    }

    private void CropScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } step) CropStep(step);
    }

    private void ReplaceWithPasted_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step || !PastedScreenshots.HasPictures(SafeClipboard())) return;
        try
        {
            var data = SafeClipboard()!;
            var files = PastedScreenshots.PictureFiles(data);
            string path = files.Count > 0 ? PastedScreenshots.SaveFile(files[0], _guide) : PastedScreenshots.Save(data, _guide)[0];
            SetScreenshot(step, path);
            SetStatus($"Screenshot replaced in {NameOf(step)}.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not paste the picture", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ReplaceWithFile_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step) return;
        var dlg = new OpenFileDialog { Title = $"Choose a picture for {NameOf(step)}", Filter = PastedScreenshots.FileFilter };
        if (CurrentGuideFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            SetScreenshot(step, PastedScreenshots.SaveFile(dlg.FileName, _guide));
            SetStatus($"Screenshot replaced in {NameOf(step)}.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not open the picture", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { Image: { } image } step) return;
        try
        {
            Clipboard.SetImage(image);
            SetStatus($"Screenshot of {NameOf(step)} copied.");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not copy the screenshot", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void RemoveScreenshot_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } step) return;
        SetScreenshot(step, null);
        SetStatus($"Screenshot removed from {NameOf(step)}. To add one, select it and press Ctrl+V.");
    }

    // Dropping picture files onto the window: new steps after the card they're dropped on, or at the end.
    // Preview events, so text boxes (which take drops themselves) don't get them; anything else is left alone.

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (PastedScreenshots.PictureFiles(e.Data).Count == 0) return;
        e.Effects = _recorder.IsRecording ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (_recorder.IsRecording) return;
        var files = PastedScreenshots.PictureFiles(e.Data);
        if (files.Count == 0) return;
        // Like pasting: into the item it's dropped on if that has no screenshot, otherwise new steps after it.
        PasteScreenshots(e.Data, (e.OriginalSource as FrameworkElement)?.DataContext as Step);
        e.Handled = true;
    }

    private void ToggleSubsection_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { Kind: StepKind.Heading } s) s.Level = s.Level == 2 ? 1 : 2;
    }

    private void ToggleTip_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { Kind: StepKind.Note } s) s.IsTip = !s.IsTip;
    }

    /// <summary>Inserts a heading, text, a tip or a text-only step and puts the cursor in it, ready to type.</summary>
    private void InsertItem(StepKind kind, int index, int level = 1, bool tip = false)
    {
        var item = new Step
        {
            Kind = kind,
            Level = level,
            IsTip = tip,
            Description = kind switch
            {
                StepKind.Heading => level == 2 ? "New sub-section" : "New section",
                StepKind.Note => tip ? "Type your tip here." : "Type your instructions here.",
                _ => "Describe this step."
            }
        };
        _guide.Steps.Insert(Math.Clamp(index, 0, _guide.Steps.Count), item);
        StepsList.SelectedItem = item;
        FocusDescription(item);
        if (kind == StepKind.Heading && index >= _guide.Steps.Count - 1)
            SetStatus("Section added. Type its name, then click Record to record the steps that go under it.");
    }

    private void FocusDescription(Step item)
    {
        StepsList.ScrollIntoView(item);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (StepsList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container) return;
            if (item.IsHeading && FindChild<TextBox>(container) is { } heading)
            {
                heading.Focus();
                heading.SelectAll();
            }
            else if (!item.IsHeading && FindChild<RichEdit>(container) is { } text)
            {
                text.Focus();
                text.SelectAllText();
            }
        });
    }

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Adds saved guides to the end of this one, each under a heading made from its title.</summary>
    private void AddGuide_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording) return;
        var dlg = new OpenFileDialog
        {
            Filter = "Guide (*.guide)|*.guide",
            Multiselect = true,
            Title = "Add saved guides as sections (select several to add them all)"
        };
        if (CurrentGuideFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) == true) AddGuides(dlg.FileNames);
    }

    private void AddGuides(IEnumerable<string> files)
    {
        var loaded = new List<(string Title, List<Step> Steps, string File)>();
        foreach (var file in files)
        {
            if (_guide.FilePath is { } open && string.Equals(Path.GetFullPath(file), Path.GetFullPath(open), StringComparison.OrdinalIgnoreCase))
                continue; // adding a guide to itself is almost certainly a mistake
            try
            {
                var (title, steps) = GuideStore.ReadSteps(file, _guide);
                loaded.Add((title, steps, file));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"{Path.GetFileName(file)}: {ex.Message}", "Could not add guide", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        if (loaded.Count == 0) return;

        // Put "1. ...", "2. ...", "10. ..." in number order, whatever order the files were picked in.
        loaded.Sort((a, b) =>
        {
            int c = LeadingNumber(a.Title).CompareTo(LeadingNumber(b.Title));
            return c != 0 ? c : string.Compare(a.Title, b.Title, StringComparison.CurrentCultureIgnoreCase);
        });

        // The steps already here become the first section, so they need a heading too.
        if (_guide.Steps.Count > 0 && _guide.Steps[0].Kind != StepKind.Heading)
            _guide.Steps.Insert(0, new Step
            {
                Kind = StepKind.Heading,
                Description = _guide.Title == "Untitled guide" && _guide.FilePath is { } f ? Path.GetFileNameWithoutExtension(f) : _guide.Title
            });

        int added = 0;
        int firstNew = _guide.Steps.Count;
        foreach (var (title, steps, file) in loaded)
        {
            if (steps.Count == 0 || steps[0].Kind != StepKind.Heading)
            {
                string heading = string.IsNullOrWhiteSpace(title) || title == "Untitled guide"
                    ? Path.GetFileNameWithoutExtension(file) : title;
                _guide.Steps.Add(new Step { Kind = StepKind.Heading, Description = heading });
            }
            foreach (var step in steps) _guide.Steps.Add(step);
            added += steps.Count(x => x.Kind == StepKind.Step);
        }
        if (firstNew < _guide.Steps.Count) ScrollToLater(_guide.Steps[firstNew], toTop: true); // the first new section's heading
        SetStatus(loaded.Count == 1
            ? $"Added \"{loaded[0].Title}\" as a section ({added} steps)."
            : $"Added {loaded.Count} guides as sections ({added} steps). Give the whole guide a title at the top.");
    }

    private static int LeadingNumber(string s)
    {
        int i = 0;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        int start = i;
        while (i < s.Length && char.IsDigit(s[i])) i++;
        return i > start && int.TryParse(s[start..i], out int n) ? n : int.MaxValue;
    }

    private void StepsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBoxBase) return; // Delete in a text box deletes text, not the step
        if (e.Key == Key.Delete && StepsList.SelectedItem is Step s)
        {
            _guide.Steps.Remove(s);
            e.Handled = true;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // Ctrl+Shift+C anywhere, or Ctrl+C / Ctrl+A when not editing text: copy the whole guide.
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool inText = Keyboard.FocusedElement is TextBoxBase;
        if (ctrl && e.Key == Key.C && (shift || !inText))
        {
            Copy_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (ctrl && !shift && e.Key == Key.V && !_recorder.IsRecording && SafeClipboard() is { } data
                 && PastedScreenshots.HasPictures(data) && !(inText && PastedScreenshots.HasText(data)))
        {
            // A copied screenshot (text still pastes as text while you're typing): into the step being edited or
            // selected if it has no screenshot, otherwise as a new step after it.
            var target = (Keyboard.FocusedElement as FrameworkElement)?.DataContext as Step ?? StepsList.SelectedItem as Step;
            PasteScreenshots(data, target);
            e.Handled = true;
        }
        else if (ctrl && !shift && e.Key == Key.OemComma)
        {
            OpenSettings();
            e.Handled = true;
        }
        else if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            HelpWindow.ShowHelp();
            e.Handled = true;
        }
        else if (ctrl && !shift && e.Key == Key.A && !inText)
        {
            StepsList.SelectAll();
            SetStatus("All steps selected. Press Ctrl+C to copy the whole guide.");
            e.Handled = true;
        }
    }

    private void Image_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 && StepOf(sender) is { } step)
        {
            CropStep(step);
            e.Handled = true;
        }
    }

    private void Crop_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is { } step) CropStep(step);
    }

    /// <summary>
    /// Opens the crop window. Cropping is non-destructive: the step keeps its original screenshot, so the
    /// crop can be changed or undone later; the cropped copy is what's shown and exported.
    /// </summary>
    private void CropStep(Step step)
    {
        string? originalPath = step.OriginalImagePath ?? step.ImagePath;
        if (originalPath is null || !File.Exists(originalPath)) return;

        BitmapSource original;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(originalPath);
            bmp.EndInit();
            bmp.Freeze();
            original = bmp;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not open the screenshot", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var dlg = new CropWindow(original, step.CropRect, step.HighlightRect, step.IsCropped) { Owner = this };
        if (dlg.ShowDialog() != true) return;

        string? previousCrop = step.IsCropped ? step.ImagePath : null;
        if (dlg.Result is not { } r)
        {
            if (!step.IsCropped) return; // nothing to undo
            step.ImagePath = step.OriginalImagePath;
            step.OriginalImagePath = null;
            step.CropRect = null;
            SetStatus($"Showing the whole screenshot in {NameOf(step)} again.");
        }
        else
        {
            try
            {
                var cropped = new CroppedBitmap(original, new Int32Rect(r.X, r.Y, r.Width, r.Height));
                string path = _guide.NewImagePath();
                using (var fs = File.Create(path))
                {
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(cropped));
                    encoder.Save(fs);
                }
                step.OriginalImagePath ??= step.ImagePath;
                step.CropRect = r;
                step.ImagePath = path;
                SetStatus($"Screenshot in {NameOf(step)} cropped to {r.Width} × {r.Height} px. Click the crop button again to change or undo it.");
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Crop failed", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }
        _guide.IsDirty = true;

        // The previous cropped copy is no longer used; it lives in this guide's temporary folder.
        if (previousCrop is not null && previousCrop != step.ImagePath &&
            previousCrop.StartsWith(_guide.WorkFolder, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(previousCrop); } catch { /* not important */ }
        }
    }

    // ---------------- Copy / export ----------------

    private bool EnsureSteps()
    {
        if (_guide.Steps.Count > 0) return true;
        SetStatus("Nothing to export yet - record some steps first.");
        return false;
    }

    private void Copy_Click(object sender, RoutedEventArgs e) => CopyAll(ImageEmbedding.LocalFiles,
        "Copied the whole guide. Paste it into an email (Outlook), Word or OneNote.");

    private void CopyWeb_Click(object sender, RoutedEventArgs e) => CopyAll(ImageEmbedding.DataUri,
        "Copied with embedded images. Paste it into Gmail, Outlook on the web or the new Outlook.");

    private void CopyAll(ImageEmbedding embedding, string message)
    {
        if (!EnsureSteps()) return;
        try
        {
            ClipboardExporter.Copy(ExportGuide.From(_guide), embedding);
            SetStatus(message);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Copy failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureSteps()) return;
        var dlg = new SaveFileDialog { Filter = "PDF document (*.pdf)|*.pdf", FileName = SafeFileName(_guide.Title) + ".pdf" };
        if (ExportFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        var options = new PdfOptions(_settings.PdfA4, _settings.PdfFooter);
        await RunExport((g, path) => PdfExporter.Save(g, path, options), dlg.FileName, "PDF");
    }

    private async void ExportHandbook_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureSteps()) return;
        var dlg = new SaveFileDialog { Filter = "PDF document (*.pdf)|*.pdf", FileName = SafeFileName(_guide.Title) + ".pdf" };
        if (ExportFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        var options = new HandbookOptions(_settings.PdfA4, _settings.PdfFooter, _settings.HandbookColor, _settings.UsableLogo());
        await RunExport((g, path) => HandbookExporter.Save(g, path, options), dlg.FileName, "PDF handbook");
    }

    private async void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureSteps()) return;
        var dlg = new SaveFileDialog { Filter = "Web page (*.html)|*.html", FileName = SafeFileName(_guide.Title) + ".html" };
        if (ExportFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) != true) return;
        await RunExport(HtmlExporter.Save, dlg.FileName, "HTML");
    }

    private async Task RunExport(Action<ExportGuide, string> export, string path, string kind)
    {
        SetStatus($"Exporting {kind}...");
        Cursor = Cursors.Wait;
        try
        {
            var guide = ExportGuide.From(_guide); // snapshot on the UI thread, render in the background
            await Task.Run(() => export(guide, path));
            SetStatus($"Exported {kind} to {path}");
            switch (_settings.AfterExport)
            {
                case AfterExport.Open:
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    break;
                case AfterExport.ShowInFolder:
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                    break;
                case AfterExport.Ask:
                    if (MessageBox.Show(this, $"Saved {Path.GetFileName(path)}.\n\nOpen it now?", "Export complete",
                            MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception ex)
        {
            SetStatus("Export failed.");
            MessageBox.Show(this, ex.Message, "Export failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Cursor = null;
        }
    }

    private static string SafeFileName(string s)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "Guide" : s.Trim();
    }

    // ---------------- New / open / save ----------------

    private bool ConfirmDiscard()
    {
        if (!_guide.IsDirty || _guide.Steps.Count == 0) return true;
        var r = MessageBox.Show(this, "Save changes to the current guide first?", "Guide Maker",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return SaveGuide(saveAs: false);
        return true;
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording || !ConfirmDiscard()) return;
        LoadGuide(new Guide());
        SetStatus("New guide.");
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording || !ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = "Guide (*.guide)|*.guide" };
        if (GuideFolder() is { } folder) dlg.InitialDirectory = folder;
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    private void OpenFile(string path)
    {
        try
        {
            LoadGuide(GuideStore.Open(path));
            RememberGuide(path);
            SetStatus($"Opened {path}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not open guide", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveGuide(saveAs: _guide.FilePath is null);

    private bool SaveGuide(bool saveAs)
    {
        string? path = _guide.FilePath;
        if (saveAs || path is null)
        {
            var dlg = new SaveFileDialog { Filter = "Guide (*.guide)|*.guide", FileName = SafeFileName(_guide.Title) + ".guide" };
            if (GuideFolder() is { } folder) dlg.InitialDirectory = folder;
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            GuideStore.Save(_guide, path);
            RememberGuide(path);
            UpdateTitle();
            SetStatus($"Saved {path}");
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_recorder.IsRecording) StopRecording();
        if (!ConfirmDiscard())
        {
            e.Cancel = true;
            _restartAfterClose = false;
            return;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _recorder.Dispose();
        _guide.Dispose();
        _bar?.Close();
        base.OnClosed(e);
        if (_restartAfterClose) StartNewVersion();
        Application.Current.Shutdown();
    }
}
