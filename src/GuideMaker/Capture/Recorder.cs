using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Automation;
using System.Windows.Threading;
using GuideMaker.Models;

namespace GuideMaker.Capture;

public enum CaptureMode { ActiveWindow, FullScreen }

/// <summary>
/// Turns clicks into steps: screenshot at the moment of the mouse-down, then (in the background)
/// asks UI Automation what was clicked, draws a highlight and writes the description.
/// </summary>
public sealed class Recorder : IDisposable
{
    private sealed class RecordedClick
    {
        public required Step Step;
        public required ClickButton Button;
        public required int X, Y;
        /// <summary>When the latest press that belongs to this step happened (MousePress.Time).</summary>
        public uint Time;
        /// <summary>Presses that went into this step: 2 for a double-click, more for a triple-click or repeats.</summary>
        public int Presses = 1;
        public bool DoubleClick;
        public bool Done;
        public ElementInfo? Info;
        public string? AppNameForText;
    }

    /// <summary>What the hook learned about cropping a browser screenshot down to the web page.</summary>
    private sealed record PageCrop(Native.RECT? Content, Native.RECT? Popup);

    private const string ChromiumContentClass = "Chrome_RenderWidgetHostHWND";

    private static readonly HashSet<string> BrowserExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "brave", "vivaldi", "opera", "chromium", "firefox", "waterfox", "librewolf", "arc"
    };

    private readonly ConcurrentDictionary<uint, bool> _browserByPid = new();

    private System.Threading.Timer? _hoverTimer;
    private int _priming;
    private int _restTicks;
    private Native.POINT _lastHover;

    private System.IO.StreamWriter? _log;
    private Action<string>? _logSink;
    private readonly object _logLock = new();

    /// <summary>
    /// Log of how each click was described (what UI Automation returned, what was tried). Rewritten for
    /// every recording; useful when a description comes out wrong.
    /// </summary>
    public static string LogPath { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "GuideMaker", "describe.log");

    private readonly Dispatcher _dispatcher;
    private readonly MouseHook _hook = new();
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private RecordedClick? _last;

    /// <summary>Buttons the hook has seen pressed and not yet released (indexed by ClickButton).</summary>
    private readonly bool[] _held = new bool[3];

    public Recorder(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _hook.MouseDown += OnMouseDown;
        _hook.MouseUp += b => _held[(int)b] = false;
    }

    public Guide? Guide { get; private set; }
    public CaptureMode Mode { get; set; } = CaptureMode.ActiveWindow;
    public bool IsRecording => _hook.IsInstalled;
    public bool IsPaused { get; set; }

    /// <summary>In a web browser, crop screenshots to the web page (no tabs, address bar or bookmarks).</summary>
    public bool PageOnly { get; set; } = true;

    /// <summary>Colour of the box drawn around what was clicked; null draws nothing (the area is still remembered).</summary>
    public Color? HighlightColor { get; set; } = Color.FromArgb(255, 255, 122, 0);

    public event Action<Step>? StepCaptured;

    /// <summary>Steps added by this recording so far.</summary>
    public int RecordedCount { get; private set; }

    /// <summary>True when new steps go at the end; otherwise each goes after <see cref="_after"/> (or at the top when it's null).</summary>
    private bool _append = true;
    private Step? _after;

    /// <summary>Adds a new step where this recording is putting its steps.</summary>
    private void AddStep(Step step)
    {
        var steps = Guide!.Steps;
        int index;
        if (_append) index = steps.Count;
        else if (_after is null) index = 0;
        else
        {
            index = steps.IndexOf(_after) + 1;
            if (index == 0) { _append = true; index = steps.Count; } // the step it followed was deleted: carry on at the end
        }
        steps.Insert(index, step);
        if (!_append) _after = step;
        RecordedCount++;
    }

    /// <summary>
    /// Starts recording. New steps go at the end of the guide, or with <paramref name="insertAt"/> at that position
    /// (0 is the top), each one after the one before.
    /// </summary>
    public void Start(Guide guide, int? insertAt = null)
    {
        Guide = guide;
        _append = insertAt is null || insertAt >= guide.Steps.Count;
        _after = !_append && insertAt > 0 ? guide.Steps[insertAt.Value - 1] : null;
        RecordedCount = 0;
        IsPaused = false;
        _last = null;
        Array.Clear(_held);
        _browserByPid.Clear();
        OpenLog();
        _hook.Install();
        Task.Run(WarmUpBrowsers);
        _hoverTimer = new System.Threading.Timer(_ => PrimeHover(), null, 100, 100);
    }

    public void Stop()
    {
        bool wasRecording = IsRecording;
        _hook.Uninstall();
        _hoverTimer?.Dispose();
        _hoverTimer = null;
        IsPaused = false;
        if (wasRecording) WriteLog($"Recording stopped, {RecordedCount} step{(RecordedCount == 1 ? "" : "s")} added");
        CloseLog();
    }

    /// <summary>
    /// While the mouse moves over a web page, ask Chromium what's under it, so its exact hit test is already
    /// cached when the click comes (see ElementDescriber.ChromiumExactHit). Runs on a timer thread.
    /// </summary>
    private void PrimeHover()
    {
        if (IsPaused || !IsRecording) return;
        if (Interlocked.Exchange(ref _priming, 1) == 1) return;
        try
        {
            if (!Native.GetCursorPos(out var p)) return;
            // Also refresh every few ticks while the mouse rests: a menu may have opened under it.
            bool moved = p.X != _lastHover.X || p.Y != _lastHover.Y;
            if (!moved && ++_restTicks % 3 != 0) return;
            if (moved) _restTicks = 0;
            _lastHover = p;
            if (Native.GetClassName(Native.WindowFromPoint(p)) == ChromiumContentClass)
                ElementDescriber.PrimeHitTest(p.X, p.Y);
        }
        finally { Volatile.Write(ref _priming, 0); }
    }

    private void OpenLog()
    {
        CloseLog();
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(LogPath)!);
            _log = new System.IO.StreamWriter(LogPath, append: false) { AutoFlush = true };
            _logSink = WriteLog;
            ElementDescriber.Log += _logSink;
            WriteLog($"Recording started {DateTime.Now:yyyy-MM-dd HH:mm:ss}, mode {Mode}, page only {PageOnly}");
        }
        catch { _log = null; }
    }

    private void CloseLog()
    {
        if (_logSink is not null) ElementDescriber.Log -= _logSink;
        _logSink = null;
        lock (_logLock) { _log?.Dispose(); _log = null; }
    }

    private void WriteLog(string line)
    {
        lock (_logLock)
        {
            try { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}"); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// How long the hook may hold a click while UI Automation looks at what's under the mouse. The clicked
    /// app doesn't see the click until the hook returns, so this is what lets us describe menus, drop-down
    /// lists and fields as they were *before* the click changed them. Windows drops hooks that are too slow
    /// (LowLevelHooksTimeout), so stay well under that.
    /// </summary>
    private const int HoldClickMs = 180;

    // Runs on the UI thread inside the low-level hook: keep it fast (screenshot only).
    private void OnMouseDown(MousePress press)
    {
        var (button, x, y) = (press.Button, press.X, press.Y);
        // A real mouse can't press a button twice without letting go of it in between.
        bool stillHeld = _held[(int)button];
        _held[(int)button] = true;
        if (IsPaused || Guide is null) return;
        var clock = Stopwatch.StartNew();

        var pt = new Native.POINT { X = x, Y = y };
        var hwnd = Native.WindowFromPoint(pt);
        var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
        if (root == IntPtr.Zero) root = hwnd;
        Native.GetWindowThreadProcessId(root, out uint pid);
        if (pid == _ownPid) return; // clicks on our own windows (e.g. the recording bar) are not steps
        string sentBy = press.Injected ? " (sent by software)" : "";

        if (stillHeld)
        {
            WriteLog($"   {button} pressed at {x},{y} again without being released{sentBy}: ignored");
            return;
        }

        bool isBrowser = IsBrowser(pid);
        bool chromiumContent = Native.GetClassName(hwnd) == ChromiumContentClass;
        System.Windows.Rect? popupBounds = null;
        if (chromiumContent && root != Native.GetForegroundWindow() && Native.GetWindowTitle(root).Length == 0)
        {
            // Untitled, non-activating Chromium window over the page: an open <select> list (or similar pop-up).
            var pr = Native.GetWindowBounds(root);
            popupBounds = new System.Windows.Rect(pr.Left, pr.Top, pr.Width, pr.Height);
        }
        var context = new ClickContext(isBrowser, chromiumContent, popupBounds);

        if (_last is { } last && IsRepeat(last, press))
        {
            // Pressed again on the same spot straight away: the second half of a double-click, a triple-click,
            // or presses repeating on their own. They all belong to the step they followed, however many come.
            uint gap = unchecked(press.Time - last.Time);
            last.Time = press.Time;
            last.Presses++;
            if (button == ClickButton.Left && !last.DoubleClick)
            {
                last.DoubleClick = true;
                if (last.Done) last.Step.Description = ElementDescriber.Describe(last.Info, last.Button, true, last.AppNameForText);
                WriteLog($"   pressed again {gap} ms later{sentBy}: step {last.Step.Number} is a double-click");
            }
            else
            {
                WriteLog($"   pressed again {gap} ms later{sentBy}: kept in step {last.Step.Number} ({last.Presses} presses)");
            }
            return;
        }

        WriteLog($"---- step {RecordedCount + 1}: {button} click at {x},{y} in {Native.GetProcessExeName(pid)} " +
                 $"[{Native.GetClassName(hwnd)}]{(popupBounds is null ? "" : " popup " + popupBounds)}{sentBy}");

        // Ask UI Automation what's under the mouse right away, while the app is still in its pre-click state.
        var infoTask = Task.Run(() => ElementDescriber.GetElementAt(x, y, context));

        var region = GetCaptureRegion(pt, root);
        if (region.Width <= 0 || region.Height <= 0) return;
        var crop = Mode == CaptureMode.ActiveWindow && PageOnly ? GetPageCrop(root, isBrowser) : null;

        Bitmap shot;
        try
        {
            shot = new Bitmap(region.Width, region.Height, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(shot);
            g.CopyFromScreen(region.Left, region.Top, 0, 0, new Size(region.Width, region.Height), CopyPixelOperation.SourceCopy);
        }
        catch
        {
            return; // e.g. secure desktop / UAC prompt
        }

        var step = new Step { Description = "Capturing...", IsPending = true };
        AddStep(step);
        var click = new RecordedClick { Step = step, Button = button, X = x, Y = y, Time = press.Time };
        _last = click;
        StepCaptured?.Invoke(step);

        int remaining = HoldClickMs - (int)clock.ElapsedMilliseconds;
        if (remaining > 0) infoTask.Wait(remaining);

        var guide = Guide;
        Task.Run(() => Finish(click, shot, region, pid, guide, infoTask, crop));
    }

    /// <summary>
    /// True when <paramref name="press"/> is the same button on the same spot within the double-click time of the
    /// last press that went into <paramref name="last"/>. Times come from Windows, not from when the hook got
    /// round to them, so a press that waited while the previous screenshot was taken still counts.
    /// </summary>
    private static bool IsRepeat(RecordedClick last, MousePress press) =>
        press.Button == last.Button
        && unchecked(press.Time - last.Time) <= Native.GetDoubleClickTime()
        && Math.Abs(last.X - press.X) <= 4 && Math.Abs(last.Y - press.Y) <= 4;

    private Native.RECT GetCaptureRegion(Native.POINT pt, IntPtr root)
    {
        var monitor = Native.GetMonitorBounds(pt);
        if (Mode == CaptureMode.FullScreen) return monitor;

        var r = Native.GetWindowBounds(root);
        // Menus, drop-downs and tooltips are their own small windows: include the main window around them.
        if (r.Width < 400 || r.Height < 300)
        {
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != root)
            {
                var f = Native.GetWindowBounds(fg);
                r = new Native.RECT
                {
                    Left = Math.Min(r.Left, f.Left), Top = Math.Min(r.Top, f.Top),
                    Right = Math.Max(r.Right, f.Right), Bottom = Math.Max(r.Bottom, f.Bottom)
                };
            }
        }
        // Clip to the monitor the click happened on.
        var clipped = new Native.RECT
        {
            Left = Math.Max(r.Left, monitor.Left), Top = Math.Max(r.Top, monitor.Top),
            Right = Math.Min(r.Right, monitor.Right), Bottom = Math.Min(r.Bottom, monitor.Bottom)
        };
        if (clipped.Width < 50 || clipped.Height < 50) return monitor;
        return clipped;
    }

    private bool IsBrowser(uint pid) =>
        _browserByPid.GetOrAdd(pid, p => Native.GetProcessExeName(p) is { } exe && BrowserExes.Contains(exe));

    /// <summary>
    /// Works out the browser window the click belongs to and, for Chromium browsers (Chrome, Edge, Brave...),
    /// the rectangle of the web page. Returns null when the click is not in a browser.
    /// </summary>
    private PageCrop? GetPageCrop(IntPtr root, bool rootIsBrowser)
    {
        IntPtr main = IntPtr.Zero;
        Native.RECT? popup = null;
        var rootRect = Native.GetWindowBounds(root);
        if (rootIsBrowser && rootRect.Width >= 400 && rootRect.Height >= 300)
        {
            main = root;
        }
        else
        {
            // Small windows such as a <select> drop-down or autofill list: crop around the main browser window's page.
            var fg = Native.GetForegroundWindow();
            Native.GetWindowThreadProcessId(fg, out uint fgPid);
            if (fg != IntPtr.Zero && IsBrowser(fgPid))
            {
                main = fg;
                if (rootIsBrowser) popup = rootRect;
            }
        }
        if (main == IntPtr.Zero) return null;
        return new PageCrop(FindChromiumContent(main)?.Rect, popup);
    }

    /// <summary>The visible web-page child window of a Chromium browser window (largest, if there are several).</summary>
    private static (IntPtr Hwnd, Native.RECT Rect)? FindChromiumContent(IntPtr topLevel)
    {
        (IntPtr, Native.RECT)? best = null;
        long bestArea = 0;
        Native.EnumChildWindows(topLevel, (h, _) =>
        {
            if (Native.IsWindowVisible(h) && Native.GetClassName(h) == ChromiumContentClass && Native.GetWindowRect(h, out var r))
            {
                long area = (long)r.Width * r.Height;
                if (area > bestArea) { bestArea = area; best = (h, r); }
            }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    /// <summary>
    /// Browsers only build their accessibility tree once a client asks for it. Ask now, so the first
    /// recorded click in an already-open browser gets a proper description.
    /// </summary>
    private void WarmUpBrowsers()
    {
        var windows = new List<IntPtr>();
        Native.EnumWindows((h, _) =>
        {
            if (Native.IsWindowVisible(h))
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (IsBrowser(pid)) windows.Add(h);
            }
            return true;
        }, IntPtr.Zero);

        foreach (var h in windows)
        {
            try
            {
                var target = FindChromiumContent(h)?.Hwnd ?? h;
                var element = AutomationElement.FromHandle(target);
                var walker = TreeWalker.ControlViewWalker;
                var child = walker.GetFirstChild(element);
                if (child is not null) walker.GetFirstChild(child);
            }
            catch { /* best effort */ }
        }
    }

    // Background thread.
    private void Finish(RecordedClick click, Bitmap shot, Native.RECT region, uint pid, Guide guide,
        Task<ElementInfo?> infoTask, PageCrop? crop)
    {
        ElementInfo? info;
        try { info = infoTask.Wait(TimeSpan.FromSeconds(10)) ? infoTask.Result : null; }
        catch { info = null; }
        string? appName = GetAppName(pid);

        string? imagePath = null;
        PixelRect? highlight = null;
        try
        {
            var marked = DrawHighlight(shot, info, click.X - region.Left, click.Y - region.Top, region, HighlightColor);
            var offset = Point.Empty;
            if (crop is not null && GetPageRect(crop, info, click) is { } page)
                (shot, offset) = CropTo(shot, page, region);
            // Remember where the highlight is in the final image, for "Focus on click" in the crop window.
            var h = Rectangle.Intersect(
                Rectangle.Round(new RectangleF(marked.X - offset.X, marked.Y - offset.Y, marked.Width, marked.Height)),
                new Rectangle(0, 0, shot.Width, shot.Height));
            if (h.Width > 0 && h.Height > 0) highlight = new PixelRect(h.X, h.Y, h.Width, h.Height);
            using (shot)
            {
                imagePath = guide.NewImagePath();
                shot.Save(imagePath, ImageFormat.Png);
            }
        }
        catch { /* keep the step even if the image could not be written */ }

        _dispatcher.BeginInvoke(() =>
        {
            var step = click.Step;
            int index = guide.Steps.IndexOf(step);
            if (index < 0) return; // deleted while we were working

            step.AppName = appName;
            // Mention the application only when it changes, so the guide doesn't repeat "in Excel" every line.
            string? previousApp = index > 0 ? guide.Steps[index - 1].AppName : null;
            click.AppNameForText = appName != null && !string.Equals(appName, previousApp, StringComparison.OrdinalIgnoreCase)
                ? appName : null;
            click.Info = info;
            click.Done = true;

            step.Description = ElementDescriber.Describe(info, click.Button, click.DoubleClick, click.AppNameForText);
            WriteLog($"step {step.Number} => {step.Description}");
            step.ImagePath = imagePath;
            step.HighlightRect = highlight;
            step.IsPending = false;
        });
    }

    /// <summary>Screen rectangle of the web page to crop to, or null to keep the whole window.</summary>
    private static System.Windows.Rect? GetPageRect(PageCrop crop, ElementInfo? info, RecordedClick click)
    {
        System.Windows.Rect? page = null;
        if (crop.Content is { } c)
            page = new System.Windows.Rect(c.Left, c.Top, c.Width, c.Height);   // Chromium: the page's own window
        else if (info is { InWebPage: true, PageBounds: { IsEmpty: false } pb })
            page = pb;                                                        // Firefox etc.: the web document's bounds

        if (page is not { } p) return null;
        if (p.Contains(click.X, click.Y)) return p;
        if (crop.Popup is { } pop)                                            // drop-down list hanging off the page
            return System.Windows.Rect.Union(p, new System.Windows.Rect(pop.Left, pop.Top, pop.Width, pop.Height));
        return null;                                                          // click on tabs / address bar: show the browser
    }

    /// <summary>Crops to a screen rectangle; also returns where the crop starts in the original bitmap.</summary>
    private static (Bitmap Bitmap, Point Offset) CropTo(Bitmap shot, System.Windows.Rect screenRect, Native.RECT region)
    {
        var r = Rectangle.Intersect(
            new Rectangle((int)screenRect.X - region.Left, (int)screenRect.Y - region.Top, (int)screenRect.Width, (int)screenRect.Height),
            new Rectangle(0, 0, shot.Width, shot.Height));
        if (r.Width < 50 || r.Height < 50 || r.Size == shot.Size) return (shot, Point.Empty);
        var cropped = shot.Clone(r, shot.PixelFormat);
        shot.Dispose();
        return (cropped, r.Location);
    }

    private static string? GetAppName(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string? desc = null;
            try { desc = p.MainModule?.FileVersionInfo.FileDescription; } catch { /* elevated or 32/64-bit mismatch */ }
            if (string.IsNullOrWhiteSpace(desc)) desc = p.ProcessName;
            if (desc.Equals("explorer", StringComparison.OrdinalIgnoreCase) || desc.Equals("Windows Explorer", StringComparison.OrdinalIgnoreCase))
                return "File Explorer";
            return desc.Trim();
        }
        catch { return null; }
    }

    /// <summary>
    /// Draws the box (or circle) around what was clicked and returns the area it covers. With no colour
    /// nothing is drawn, but the area is still returned for "Focus on click" in the crop window.
    /// </summary>
    private static RectangleF DrawHighlight(Bitmap bmp, ElementInfo? info, int clickX, int clickY, Native.RECT region, Color? color)
    {
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Max(1f, bmp.Width / 1400f);
        bool draw = color is not null;
        var accent = color ?? Color.Transparent;
        using var outer = new Pen(Color.FromArgb(90, accent), 8 * scale);
        using var inner = new Pen(accent, 3 * scale);

        bool useBox = false;
        RectangleF box = default;
        if (info is not null && !info.Bounds.IsEmpty && info.Bounds.Width > 2 && info.Bounds.Height > 2)
        {
            box = new RectangleF((float)info.Bounds.X - region.Left, (float)info.Bounds.Y - region.Top,
                (float)info.Bounds.Width, (float)info.Bounds.Height);
            double areaRatio = (box.Width * box.Height) / (double)(bmp.Width * bmp.Height);
            // Only box reasonably small controls that actually contain the click.
            useBox = areaRatio < 0.25 && box.Contains(clickX, clickY);
        }

        if (useBox)
        {
            float pad = 4 * scale;
            box.Inflate(pad, pad);
            if (draw)
            {
                using var path = RoundedRect(box, 6 * scale);
                g.DrawPath(outer, path);
                g.DrawPath(inner, path);
            }
            return box;
        }
        else
        {
            float r = 22 * scale;
            if (draw)
            {
                using var fill = new SolidBrush(Color.FromArgb(60, accent));
                g.FillEllipse(fill, clickX - r, clickY - r, 2 * r, 2 * r);
                g.DrawEllipse(outer, clickX - r, clickY - r, 2 * r, 2 * r);
                g.DrawEllipse(inner, clickX - r, clickY - r, 2 * r, 2 * r);
            }
            return new RectangleF(clickX - r, clickY - r, 2 * r, 2 * r);
        }
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose() => _hook.Dispose();
}
