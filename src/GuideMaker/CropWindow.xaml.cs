using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using GuideMaker.Models;

namespace GuideMaker;

/// <summary>
/// Lets the user pick the part of a screenshot to keep. Coordinates inside <see cref="Surface"/> are image
/// pixels (the Viewbox scales the whole thing to fit), so the selection maps straight onto the bitmap.
/// </summary>
public partial class CropWindow : Window
{
    private enum DragMode { None, New, Move, NW, N, NE, E, SE, S, SW, W }

    private const double MinSize = 8; // image pixels
    private static readonly DragMode[] HandleModes =
        { DragMode.NW, DragMode.N, DragMode.NE, DragMode.E, DragMode.SE, DragMode.S, DragMode.SW, DragMode.W };

    private readonly double _width, _height;
    private readonly PixelRect? _highlight;
    private readonly Rectangle[] _handles = new Rectangle[8];
    private Rect _selection;
    private DragMode _drag;
    private Point _dragStart;
    private Rect _selectionAtStart;
    private double _scale = 1; // screen units per image pixel

    /// <summary>The area to keep, or null for the whole image.</summary>
    public PixelRect? Result { get; private set; }

    /// <summary>The user chose "Restore original".</summary>
    public bool ResetRequested { get; private set; }

    public CropWindow(BitmapSource image, PixelRect? current, PixelRect? highlight, bool isCropped)
    {
        InitializeComponent();
        Ui.TitleBar.Apply(this, Color.FromRgb(0x17, 0x18, 0x1A), Color.FromRgb(0xE8, 0xEA, 0xED), dark: true);
        _width = image.PixelWidth;
        _height = image.PixelHeight;
        _highlight = highlight;

        Picture.Source = image;
        Surface.Width = _width;
        Surface.Height = _height;

        for (int i = 0; i < _handles.Length; i++)
        {
            _handles[i] = new Rectangle { Fill = Brushes.White, Stroke = (Brush)FindResource("Accent"), IsHitTestVisible = false };
            Overlay.Children.Add(_handles[i]);
        }

        ResetButton.Visibility = isCropped ? Visibility.Visible : Visibility.Collapsed;
        FocusButton.IsEnabled = highlight is not null;
        _selection = current is { } c ? new Rect(c.X, c.Y, c.Width, c.Height) : FullImage;

        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => UpdateVisuals();
    }

    private Rect FullImage => new(0, 0, _width, _height);

    // ---------------- Buttons / keys ----------------

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        var r = Snap(_selection);
        Result = r.X == 0 && r.Y == 0 && r.Width == (int)_width && r.Height == (int)_height ? null : r;
        DialogResult = true;
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        ResetRequested = true;
        Result = null;
        DialogResult = true;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => SetSelection(FullImage);

    private void Focus_Click(object sender, RoutedEventArgs e)
    {
        if (_highlight is not { } h) return;
        // A comfortable area around the highlighted control: several times its size, but at least
        // ~640x400 so the reader still sees where on the screen it is.
        double w = Math.Min(_width, Math.Max(h.Width * 3, 640));
        double hgt = Math.Min(_height, Math.Max(h.Height * 4, 400));
        double cx = h.X + h.Width / 2.0, cy = h.Y + h.Height / 2.0;
        double x = Math.Clamp(cx - w / 2, 0, _width - w);
        double y = Math.Clamp(cy - hgt / 2, 0, _height - hgt);
        SetSelection(new Rect(x, y, w, hgt));
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control) { SelectAll_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None && FocusButton.IsEnabled) { Focus_Click(this, e); e.Handled = true; }
    }

    // ---------------- Mouse ----------------

    private void Overlay_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var p = Clamp(e.GetPosition(Overlay));
        _drag = HitTest(p);
        _dragStart = p;
        _selectionAtStart = _selection;
        Overlay.CaptureMouse();
        e.Handled = true;
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        var p = Clamp(e.GetPosition(Overlay));
        if (_drag == DragMode.None)
        {
            Overlay.Cursor = CursorFor(HitTest(p));
            return;
        }

        double dx = p.X - _dragStart.X, dy = p.Y - _dragStart.Y;
        var s = _selectionAtStart;
        switch (_drag)
        {
            case DragMode.New:
                SetSelection(new Rect(_dragStart, p), allowTiny: true);
                return;
            case DragMode.Move:
                SetSelection(new Rect(Math.Clamp(s.X + dx, 0, _width - s.Width), Math.Clamp(s.Y + dy, 0, _height - s.Height), s.Width, s.Height));
                return;
        }

        double left = s.Left, top = s.Top, right = s.Right, bottom = s.Bottom;
        if (_drag is DragMode.W or DragMode.NW or DragMode.SW) left = Math.Min(s.Left + dx, right - MinSize);
        if (_drag is DragMode.E or DragMode.NE or DragMode.SE) right = Math.Max(s.Right + dx, left + MinSize);
        if (_drag is DragMode.N or DragMode.NW or DragMode.NE) top = Math.Min(s.Top + dy, bottom - MinSize);
        if (_drag is DragMode.S or DragMode.SW or DragMode.SE) bottom = Math.Max(s.Bottom + dy, top + MinSize);
        SetSelection(new Rect(new Point(left, top), new Point(right, bottom)));
    }

    private void Overlay_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_drag == DragMode.New && (_selection.Width < MinSize || _selection.Height < MinSize))
            SetSelection(_selectionAtStart); // a click, not a drag: keep the previous selection
        _drag = DragMode.None;
        Overlay.ReleaseMouseCapture();
    }

    private DragMode HitTest(Point p)
    {
        double tolerance = 9 / _scale;
        var points = HandlePoints(_selection);
        for (int i = 0; i < points.Length; i++)
            if (Math.Abs(p.X - points[i].X) <= tolerance && Math.Abs(p.Y - points[i].Y) <= tolerance)
                return HandleModes[i];
        // Edges are easier to grab than the small handles.
        var s = _selection;
        bool inY = p.Y > s.Top && p.Y < s.Bottom, inX = p.X > s.Left && p.X < s.Right;
        if (inY && Math.Abs(p.X - s.Left) <= tolerance) return DragMode.W;
        if (inY && Math.Abs(p.X - s.Right) <= tolerance) return DragMode.E;
        if (inX && Math.Abs(p.Y - s.Top) <= tolerance) return DragMode.N;
        if (inX && Math.Abs(p.Y - s.Bottom) <= tolerance) return DragMode.S;
        return s.Contains(p) && s != FullImage ? DragMode.Move : DragMode.New;
    }

    private static Cursor CursorFor(DragMode mode) => mode switch
    {
        DragMode.NW or DragMode.SE => Cursors.SizeNWSE,
        DragMode.NE or DragMode.SW => Cursors.SizeNESW,
        DragMode.N or DragMode.S => Cursors.SizeNS,
        DragMode.E or DragMode.W => Cursors.SizeWE,
        DragMode.Move => Cursors.SizeAll,
        _ => Cursors.Cross
    };

    // ---------------- Selection ----------------

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, _width), Math.Clamp(p.Y, 0, _height));

    private void SetSelection(Rect r, bool allowTiny = false)
    {
        r.Intersect(FullImage);
        if (r.IsEmpty) return;
        if (!allowTiny && (r.Width < MinSize || r.Height < MinSize)) return;
        _selection = r;
        UpdateVisuals();
    }

    private PixelRect Snap(Rect r)
    {
        int x = (int)Math.Round(r.X), y = (int)Math.Round(r.Y);
        int w = (int)Math.Round(r.Right) - x, h = (int)Math.Round(r.Bottom) - y;
        w = Math.Clamp(w, 1, (int)_width - x);
        h = Math.Clamp(h, 1, (int)_height - y);
        return new PixelRect(x, y, w, h);
    }

    private static Point[] HandlePoints(Rect s) => new[]
    {
        s.TopLeft, new Point(s.Left + s.Width / 2, s.Top), s.TopRight, new Point(s.Right, s.Top + s.Height / 2),
        s.BottomRight, new Point(s.Left + s.Width / 2, s.Bottom), s.BottomLeft, new Point(s.Left, s.Top + s.Height / 2)
    };

    private void View_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateVisuals();

    private void UpdateVisuals()
    {
        // Keep borders and handles the same size on screen however much the screenshot is scaled.
        if (View.ActualWidth > 0 && View.ActualHeight > 0)
            _scale = Math.Min(1, Math.Min(View.ActualWidth / _width, View.ActualHeight / _height));

        var s = _selection;
        Mask.Data = new GeometryGroup
        {
            FillRule = FillRule.EvenOdd,
            Children = { new RectangleGeometry(FullImage), new RectangleGeometry(s) }
        };

        Frame.StrokeThickness = 2 / _scale;
        Canvas.SetLeft(Frame, s.X);
        Canvas.SetTop(Frame, s.Y);
        Frame.Width = s.Width;
        Frame.Height = s.Height;

        double size = 10 / _scale;
        var points = HandlePoints(s);
        for (int i = 0; i < _handles.Length; i++)
        {
            _handles[i].Width = _handles[i].Height = size;
            _handles[i].StrokeThickness = 1.5 / _scale;
            Canvas.SetLeft(_handles[i], points[i].X - size / 2);
            Canvas.SetTop(_handles[i], points[i].Y - size / 2);
            _handles[i].Visibility = s == FullImage ? Visibility.Collapsed : Visibility.Visible;
        }

        var snapped = Snap(s);
        SizeText.Text = s == FullImage
            ? $"Whole screenshot · {(int)_width} × {(int)_height} px"
            : $"Keeping {snapped.Width} × {snapped.Height} px of {(int)_width} × {(int)_height}";
    }
}
