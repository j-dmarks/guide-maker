using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GuideMaker.Ui;

/// <summary>
/// Colours a window's title bar so it blends with the window's own top bar (Windows 11). On older
/// Windows versions the calls fail quietly and the normal title bar is shown.
/// </summary>
public static class TitleBar
{
    /// <summary>
    /// Colours the title bar like the palette colour <paramref name="captionKey"/> (such as "Surface" or "WindowBg"),
    /// and again whenever the app switches between light and dark mode.
    /// </summary>
    public static void Follow(Window window, string captionKey)
    {
        void Update()
        {
            var caption = (window.TryFindResource(captionKey) as SolidColorBrush)?.Color ?? Colors.White;
            var text = (window.TryFindResource("TextPrimary") as SolidColorBrush)?.Color ?? Colors.Black;
            Apply(window, caption, text, Theme.IsDark);
        }
        Update();
        Theme.Changed += Update;
        window.Closed += (_, _) => Theme.Changed -= Update;
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window, Color caption, Color text, bool dark = false, Color? border = null)
    {
        void Set(IntPtr hwnd)
        {
            int darkMode = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            int c = ToColorRef(caption);
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref c, sizeof(int));
            int t = ToColorRef(text);
            DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref t, sizeof(int));
            if (border is { } b)
            {
                int bc = ToColorRef(b);
                DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref bc, sizeof(int));
            }
        }

        var helper = new WindowInteropHelper(window);
        if (helper.Handle != IntPtr.Zero) Set(helper.Handle);
        else window.SourceInitialized += (_, _) => Set(helper.Handle);
    }

    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}
