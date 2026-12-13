using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BaBaBooeyStrap.Core.Models.Enums;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace BaBaBooeyStrap.App.Services;

public static class ThemeService
{
    private static readonly Brush WarningForegroundDark = Freeze(0xFF, 0xF5, 0x9E, 0x0B);
    private static readonly Brush WarningBackgroundDark = Freeze(0x33, 0xF5, 0x9E, 0x0B);
    private static readonly Brush WarningBorderDark = Freeze(0xFF, 0xF5, 0x9E, 0x0B);

    private static readonly Brush WarningForegroundLight = Freeze(0xFF, 0x92, 0x40, 0x0E);
    private static readonly Brush WarningBackgroundLight = Freeze(0x1F, 0xD9, 0x77, 0x06);
    private static readonly Brush WarningBorderLight = Freeze(0xFF, 0xD9, 0x77, 0x06);
    public static ApplicationTheme ResolveApplicationTheme(Theme theme, SystemTheme? systemThemeOverride = null) =>
        ResolveApplicationTheme(ToThemeMode(theme), systemThemeOverride);

    public static ApplicationTheme ResolveApplicationTheme(ThemeMode themeMode, SystemTheme? systemThemeOverride = null)
    {
        return themeMode switch
        {
            ThemeMode.Light => ApplicationTheme.Light,
            ThemeMode.Dark => ApplicationTheme.Dark,
            _ => ResolveFromSystemTheme(systemThemeOverride ?? GetCurrentSystemTheme())
        };
    }

    internal static ThemeMode ToThemeMode(Theme theme) => theme switch
    {
        Theme.Light => ThemeMode.Light,
        Theme.Dark => ThemeMode.Dark,
        _ => ThemeMode.System
    };

    internal static Theme ToLegacyTheme(ThemeMode themeMode) => themeMode switch
    {
        ThemeMode.Light => Theme.Light,
        ThemeMode.Dark => Theme.Dark,
        _ => Theme.Default
    };

    private static SystemTheme GetCurrentSystemTheme()
    {
        try
        {
            SystemThemeManager.UpdateSystemThemeCache();
            return ApplicationThemeManager.GetSystemTheme();
        }
        catch
        {
            return SystemTheme.Dark;
        }
    }

    private static ApplicationTheme ResolveFromSystemTheme(SystemTheme systemTheme)
    {
        return systemTheme switch
        {
            SystemTheme.Light or SystemTheme.HCWhite or SystemTheme.Sunrise or SystemTheme.Flow => ApplicationTheme.Light,
            _ => ApplicationTheme.Dark
        };
    }

    public static void ApplyTheme(Theme theme, WindowBackdropType backdrop, Window? watchedWindow = null) =>
        ApplyTheme(ToThemeMode(theme), backdrop, watchedWindow);

    public static void ApplyTheme(ThemeMode themeMode, WindowBackdropType backdrop, Window? watchedWindow = null)
    {
        ApplicationTheme appTheme = ResolveApplicationTheme(themeMode);
        try
        {
            ApplicationThemeManager.Apply(appTheme, backdrop, true);
        }
        catch
        {
        }

        ApplyWarningBrushes(appTheme == ApplicationTheme.Light);

        if (watchedWindow != null && new WindowInteropHelper(watchedWindow).Handle != IntPtr.Zero)
        {
            UnwatchWindow(watchedWindow);
            if (themeMode == ThemeMode.System)
            {
                try
                {
                    SystemThemeWatcher.Watch(watchedWindow, backdrop, true);
                }
                catch
                {
                }
            }
        }
    }

    private static void ApplyWarningBrushes(bool isLight)
    {
        try
        {
            var app = Application.Current;
            if (app?.Resources == null)
            {
                return;
            }

            if (app.Dispatcher != null && !app.Dispatcher.CheckAccess())
            {
                return;
            }

            app.Resources["AppWarningForegroundBrush"] = isLight ? WarningForegroundLight : WarningForegroundDark;
            app.Resources["AppWarningBackgroundBrush"] = isLight ? WarningBackgroundLight : WarningBackgroundDark;
            app.Resources["AppWarningBorderBrush"] = isLight ? WarningBorderLight : WarningBorderDark;
        }
        catch
        {
        }
    }

    internal static void ApplyWorkspacePalette(ResourceDictionary resources, ThemePalette palette, bool light, byte tintOpacity)
    {
        // Each accent has a light and a dark ink variant to keep the active tab legible in either mode.
        (uint accent, uint ink, uint canvas) = (palette, light) switch
        {
            (ThemePalette.ArcticSlate, true) => (0x275773u, 0xF0FAFFu, 0xEFF5F8u),
            (ThemePalette.ArcticSlate, false) => (0x93CCE4u, 0x0D2835u, 0x121D24u),
            (ThemePalette.SakuraInk, true) => (0x873D68u, 0xFFF3F9u, 0xFAF2F6u),
            (ThemePalette.SakuraInk, false) => (0xECA7CDu, 0x39192Cu, 0x241B24u),
            (ThemePalette.EmeraldTerminal, true) => (0x16664Fu, 0xE9FFF6u, 0xEDF6F1u),
            (ThemePalette.EmeraldTerminal, false) => (0x81DEB1u, 0x093427u, 0x121F1Bu),
            (ThemePalette.DaylightPaper, true) => (0x755331u, 0xFFF8EAu, 0xF7F3EAu),
            (ThemePalette.DaylightPaper, false) => (0xEDC891u, 0x302417u, 0x25211Cu),
            (ThemePalette.Monochrome, true) => (0x141416u, 0xFFFFFFu, 0xF4F4F5u),
            (ThemePalette.Monochrome, false) => (0xF4F4F5u, 0x09090Bu, 0x09090Bu),
            (_, true) => (0x4D4594u, 0xF6F4FFu, 0xF4F3FAu),
            _ => (0xB5ADFFu, 0x221F40u, 0x191823u)
        };
        resources["WorkspaceAccentBrush"] = Rgb(accent);
        resources["WorkspaceHeroBrush"] = Rgb(accent);
        resources["WorkspaceHeroInkBrush"] = Rgb(ink);
        resources["WorkspaceCanvasBrush"] = Rgb(canvas, tintOpacity);
    }

    private static Brush Rgb(uint rgb, byte alpha = byte.MaxValue) =>
        Freeze(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static Brush Freeze(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public static void UnwatchWindow(Window? window)
    {
        if (window == null) return;

        try
        {
            SystemThemeWatcher.UnWatch(window);
        }
        catch
        {
        }
    }
}
