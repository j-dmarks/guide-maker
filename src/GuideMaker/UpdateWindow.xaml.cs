using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GuideMaker.Ui;
using GuideMaker.Updates;

namespace GuideMaker;

/// <summary>
/// Checks for a newer version, shows what's new, and downloads and installs it.
/// The caller restarts the app if <see cref="RestartRequested"/> is set.
/// </summary>
public partial class UpdateWindow : Window
{
    private enum State { Checking, UpToDate, NoReleases, Available, Downloading, Installed, CheckFailed, InstallFailed }

    private State _state;
    private ReleaseInfo? _release;
    private CancellationTokenSource? _cts;

    /// <summary>True once GitHub has answered, so the daily check can wait another day.</summary>
    public bool Checked { get; private set; }

    /// <summary>The newer version GitHub offered, if any.</summary>
    public ReleaseInfo? Available { get; private set; }

    /// <summary>The version that was installed, if the user updated.</summary>
    public ReleaseInfo? Installed { get; private set; }

    public bool RestartRequested { get; private set; }

    /// <param name="known">A newer release already found (by the check at startup), so there's no need to ask GitHub again.</param>
    public UpdateWindow(ReleaseInfo? known = null)
    {
        InitializeComponent();
        TitleBar.Apply(this, Colors.White, Color.FromRgb(0x1B, 0x1F, 0x24));
        if (known is not null) ShowAvailable(known);
        else
        {
            ShowChecking();
            Loaded += async (_, _) => await CheckAsync();
        }
    }

    private static string Current => UpdateService.Format(UpdateService.CurrentVersion);

    // ---------------- States ----------------

    private void Show(State state, string icon, string heading, string sub = "", string? notes = null, bool progress = false,
                      string? message = null, string? primary = null, string? secondary = null, bool page = true)
    {
        _state = state;
        IconText.Text = icon;
        HeadingText.Text = heading;
        SubText.Text = sub;
        SubText.Visibility = sub.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotesText.Text = notes ?? "";
        NotesPanel.Visibility = notes is null ? Visibility.Collapsed : Visibility.Visible;
        ProgressPanel.Visibility = progress ? Visibility.Visible : Visibility.Collapsed;
        MessageText.Text = message ?? "";
        MessageText.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        PrimaryButton.Content = primary;
        PrimaryButton.Visibility = primary is null ? Visibility.Collapsed : Visibility.Visible;
        SecondaryButton.Content = secondary;
        SecondaryButton.Visibility = secondary is null ? Visibility.Collapsed : Visibility.Visible;
        PageButton.Visibility = page ? Visibility.Visible : Visibility.Collapsed;
        (primary is not null ? PrimaryButton : SecondaryButton).Focus();
    }

    private void ShowChecking() =>
        Show(State.Checking, "", "Checking for updates...", "Asking GitHub for the latest version of Guide Maker.",
             secondary: "Cancel", page: false);

    private void ShowAvailable(ReleaseInfo r, string? message = null)
    {
        _release = r;
        Available = r;
        var details = new List<string> { $"You have {Current}" };
        if (r.Published is { } when) details.Add($"released {when.LocalDateTime:d MMMM yyyy}");
        if (r.Size > 0) details.Add(Megabytes(r.Size));
        string notes = UpdateService.PlainNotes(r.Notes);

        bool canInstall = UpdateService.InstallTarget is not null;
        if (!canInstall)
            message ??= "This copy of Guide Maker is a development build, so it can't replace itself. Download the new GuideMaker.exe from GitHub instead.";
        Show(State.Available, "", $"Guide Maker {UpdateService.Format(r.Version)} is available", string.Join("  ·  ", details),
             notes: notes.Length > 0 ? notes : "No details were given for this version.", message: message,
             primary: canInstall ? "Update now" : "Download...", secondary: "Later");
    }

    private void ShowInstalled(ReleaseInfo r, string target)
    {
        string? shared = IsOnNetwork(target)
            ? "Anyone who has Guide Maker open from this folder keeps their version until they close it. Everyone gets the new version the next time they open it."
            : null;
        Show(State.Installed, "", $"Guide Maker {UpdateService.Format(r.Version)} is ready",
             "Restart Guide Maker to start using it. You'll be asked to save your guide first if it has changes.",
             message: shared, primary: "Restart now", secondary: "Later", page: false);
    }

    private static bool IsOnNetwork(string path)
    {
        try
        {
            return path.StartsWith(@"\\", StringComparison.Ordinal) ||
                   new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Network;
        }
        catch { return false; }
    }

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:0.0} MB";

    // ---------------- Work ----------------

    private async Task CheckAsync()
    {
        ShowChecking();
        _cts = new CancellationTokenSource();
        try
        {
            var latest = await UpdateService.GetLatestAsync(_cts.Token);
            Checked = true;
            if (latest is null)
                Show(State.NoReleases, "", "No releases found",
                     $"You have version {Current}.",
                     message: $"There's no published version of Guide Maker on GitHub yet, or the {UpdateService.Repository} repository isn't public.",
                     primary: "Close");
            else if (UpdateService.IsNewer(latest))
                ShowAvailable(latest);
            else
            {
                _release = latest;
                Show(State.UpToDate, "", "Guide Maker is up to date",
                     $"You have version {Current}, the latest.", primary: "Close");
            }
        }
        catch (OperationCanceledException) { /* closed while checking */ }
        catch (UpdateException ex)
        {
            Show(State.CheckFailed, "", "Couldn't check for updates", $"You have version {Current}.",
                 message: ex.Message, primary: "Try again", secondary: "Close");
        }
    }

    private async Task DownloadAndInstallAsync(ReleaseInfo r, string target)
    {
        string version = UpdateService.Format(r.Version);
        Show(State.Downloading, "", $"Downloading Guide Maker {version}", $"From GitHub to {Path.GetDirectoryName(target)}",
             progress: true, secondary: "Cancel", page: false);
        DownloadProgress.Value = 0;
        ProgressText.Text = "Starting...";
        _cts = new CancellationTokenSource();
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            DownloadProgress.Value = p.Total > 0 ? (double)p.Done / p.Total : 0;
            ProgressText.Text = p.Total > 0 ? $"{Megabytes(p.Done)} of {Megabytes(p.Total)}" : Megabytes(p.Done);
        });
        try
        {
            string file = await UpdateService.DownloadAsync(r, target, progress, _cts.Token);
            ProgressText.Text = "Installing...";
            UpdateService.Install(file, target);
            Installed = r;
            ShowInstalled(r, target);
        }
        catch (OperationCanceledException)
        {
            ShowAvailable(r, "Download cancelled. Nothing was changed.");
        }
        catch (UpdateException ex)
        {
            Show(State.InstallFailed, "", "The update didn't work", $"You still have version {Current}.",
                 message: ex.Message + "\n\nYou can download the new version from GitHub instead.",
                 primary: "Open the download page", secondary: "Close", page: false);
        }
    }

    // ---------------- Buttons ----------------

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (_state)
        {
            case State.Available when _release is { } r:
                if (UpdateService.InstallTarget is { } target) await DownloadAndInstallAsync(r, target);
                else { OpenPage(); Close(); }
                break;
            case State.Installed:
                RestartRequested = true;
                Close();
                break;
            case State.CheckFailed:
                await CheckAsync();
                break;
            case State.InstallFailed:
                OpenPage();
                Close();
                break;
            default:
                Close();
                break;
        }
    }

    private void Secondary_Click(object sender, RoutedEventArgs e)
    {
        if (_state == State.Downloading) _cts?.Cancel(); // goes back to "available"
        else Close();
    }

    private void Page_Click(object sender, RoutedEventArgs e) => OpenPage();

    private void OpenPage()
    {
        try { Process.Start(new ProcessStartInfo(_release?.PageUrl ?? UpdateService.ReleasesPage) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't open the web page", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        if (SecondaryButton.IsVisible) Secondary_Click(this, e);
        else Close();
        e.Handled = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _cts?.Cancel(); // stops a check or download; the download removes its unfinished file
        base.OnClosing(e);
    }
}
