using System.Windows;
using GuideMaker.Settings;
using Microsoft.Win32;

namespace GuideMaker.Ui;

/// <summary>
/// Light or dark mode. The light colours are at the top of Themes/Theme.xaml; dark mode adds Themes/Dark.xaml, which
/// has the same keys, on top of them. Windows refer to the colours with DynamicResource, so they change straight away,
/// even while open. With <see cref="Appearance.System"/>, the mode follows Windows (Settings, Personalization, Colors)
/// and changes when Windows does.
/// </summary>
public static class Theme
{
    private const string DarkPalette = "pack://application:,,,/GuideMaker;component/Themes/Dark.xaml";
    private static ResourceDictionary? _dark;
    private static bool _listening;

    /// <summary>The user's choice: follow Windows, or always light or dark.</summary>
    public static Appearance Choice { get; private set; } = Appearance.System;

    /// <summary>Whether the windows are dark right now.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Raised after switching between light and dark (on the UI thread).</summary>
    public static event Action? Changed;

    /// <summary>Whether Windows is set to dark mode for apps. Tests replace this.</summary>
    public static Func<bool> WindowsUsesDarkMode { get; set; } = ReadWindowsSetting;

    /// <summary>Switches to the user's choice, and from then on follows Windows if that's the choice.</summary>
    public static void Use(Appearance choice)
    {
        Choice = choice;
        if (!_listening && Application.Current is { } app)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += WindowsSettingsChanged;
            app.Exit += (_, _) => SystemEvents.UserPreferenceChanged -= WindowsSettingsChanged;
        }
        Refresh();
    }

    /// <summary>Shows the mode that <see cref="Choice"/> and the Windows setting call for.</summary>
    public static void Refresh()
    {
        if (Application.Current is not { } app) return;
        bool dark = Choice switch
        {
            Appearance.Dark => true,
            Appearance.Light => false,
            _ => WindowsUsesDarkMode(),
        };
        _dark ??= new ResourceDictionary { Source = new Uri(DarkPalette) }; // pack: addresses work once the app has started
        var merged = app.Resources.MergedDictionaries;
        bool wasDark = merged.Contains(_dark);
        IsDark = dark;
        if (dark == wasDark) return;
        if (dark) merged.Add(_dark); // added last, so its colours win over the light ones
        else merged.Remove(_dark);
        Changed?.Invoke();
    }

    // Windows announces a change of light/dark mode as a settings change ("ImmersiveColorSet"). Many other changes come
    // the same way, so just look at the setting again: that's a quick registry read, and nothing happens if it's the same.
    private static void WindowsSettingsChanged(object? sender, UserPreferenceChangedEventArgs e) =>
        Application.Current?.Dispatcher.BeginInvoke(() => { if (Choice == Appearance.System) Refresh(); });

    /// <summary>Windows' "Choose your default app mode": 0 for dark, 1 (or missing, on older Windows) for light.</summary>
    public static bool ReadWindowsSetting()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }
}
