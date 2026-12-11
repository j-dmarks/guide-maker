using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using GuideRecorder.Capture;
using GuideRecorder.Export;
using GuideRecorder.Models;
using Microsoft.Win32;

namespace GuideRecorder;

public partial class MainWindow : Window
{
    private Guide _guide = null!;
    private readonly Recorder _recorder;
    private RecordingBar? _bar;

    public MainWindow()
    {
        InitializeComponent();
        _recorder = new Recorder(Dispatcher);
        _recorder.StepCaptured += _ => UpdateBar();
        LoadGuide(new Guide());

        // Open a .guide file passed on the command line (e.g. double-clicked in Explorer).
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 1 && File.Exists(args[1])) OpenFile(args[1]);
    }

    private void LoadGuide(Guide guide)
    {
        if (_guide is not null) _guide.Steps.CollectionChanged -= Steps_CollectionChanged;
        _guide = guide;
        _guide.Steps.CollectionChanged += Steps_CollectionChanged;
        _guide.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Guide.IsDirty)) UpdateTitle(); };
        foreach (var s in _guide.Steps) s.PropertyChanged += Step_PropertyChanged;
        DataContext = _guide;
        UpdateEmptyState();
        UpdateTitle();
    }

    private void Steps_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
            foreach (Step s in e.NewItems) s.PropertyChanged += Step_PropertyChanged;
        UpdateEmptyState();
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add && e.NewItems?.Count == 1)
            StepsList.ScrollIntoView(e.NewItems[0]);
    }

    private void Step_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Step.Description) && sender is Step { IsPending: false }) _guide.IsDirty = true;
    }

    private void UpdateEmptyState() =>
        EmptyState.Visibility = _guide.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void UpdateTitle()
    {
        string name = _guide.FilePath is null ? "Untitled" : Path.GetFileNameWithoutExtension(_guide.FilePath);
        Title = $"{name}{(_guide.IsDirty ? " *" : "")} - Guide Recorder";
    }

    private void SetStatus(string text) => StatusText.Text = text;

    // ---------------- Recording ----------------

    private void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsRecording) return;
        _recorder.Mode = CaptureModeBox.SelectedIndex == 1 ? Capture.CaptureMode.FullScreen : Capture.CaptureMode.ActiveWindow;
        _recorder.PageOnly = PageOnlyBox.IsChecked == true;
        try
        {
            _recorder.Start(_guide);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Could not start recording", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _bar = new RecordingBar();
        _bar.PauseToggled += (_, _) => { _recorder.IsPaused = !_recorder.IsPaused; UpdateBar(); };
        _bar.StopRequested += (_, _) => StopRecording();
        _bar.Show();
        UpdateBar();
        WindowState = WindowState.Minimized;
        SetStatus("Recording... every click in another application becomes a step.");
    }

    private void CaptureMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (PageOnlyBox is not null) PageOnlyBox.IsEnabled = CaptureModeBox.SelectedIndex == 0; // full screen means everything
    }

    private void UpdateBar() => _bar?.SetState(_recorder.IsPaused, _guide.Steps.Count);

    private void StopRecording()
    {
        _recorder.Stop();
        _bar?.Close();
        _bar = null;
        WindowState = WindowState.Normal;
        Activate();
        SetStatus($"Recording stopped. {_guide.Steps.Count} steps. Edit descriptions, then Copy all or Export.");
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

    private void InsertNote_Click(object sender, RoutedEventArgs e)
    {
        if (StepOf(sender) is not { } s) return;
        int i = _guide.Steps.IndexOf(s);
        var note = new Step { Description = "Type a note or instruction here." };
        _guide.Steps.Insert(i + 1, note);
        StepsList.SelectedItem = note;
    }

    private void StepsList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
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
        bool inText = Keyboard.FocusedElement is TextBox;
        if (ctrl && e.Key == Key.C && (shift || !inText))
        {
            Copy_Click(this, new RoutedEventArgs());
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
            SetStatus($"Step {step.Number}: showing the whole screenshot again.");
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
                SetStatus($"Step {step.Number}: cropped to {r.Width} × {r.Height} px. Click the crop button again to change or undo it.");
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
        if (dlg.ShowDialog(this) != true) return;
        await RunExport(PdfExporter.Save, dlg.FileName, "PDF");
    }

    private async void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureSteps()) return;
        var dlg = new SaveFileDialog { Filter = "Web page (*.html)|*.html", FileName = SafeFileName(_guide.Title) + ".html" };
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
            if (MessageBox.Show(this, $"Saved {Path.GetFileName(path)}.\n\nOpen it now?", "Export complete",
                    MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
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
        var r = MessageBox.Show(this, "Save changes to the current guide first?", "Guide Recorder",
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
        if (dlg.ShowDialog(this) == true) OpenFile(dlg.FileName);
    }

    private void OpenFile(string path)
    {
        try
        {
            LoadGuide(GuideStore.Open(path));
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
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            GuideStore.Save(_guide, path);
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
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _recorder.Dispose();
        _bar?.Close();
        base.OnClosed(e);
        Application.Current.Shutdown();
    }
}
