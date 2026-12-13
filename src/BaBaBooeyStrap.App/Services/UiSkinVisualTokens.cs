using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using Wpf.Ui.Appearance;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;

namespace BaBaBooeyStrap.App.Services;

public sealed record UiSkinPaletteTokens(
    UiStyle Skin,
    ThemePalette Palette,
    bool IsLight,
    Color CanvasColor,
    Color SurfaceColor,
    Color ElevatedColor,
    Color AccentColor,
    Color AccentSecondaryColor,
    Color InkColor,
    Color TextPrimaryColor,
    Color TextMutedColor,
    Color BorderColor,
    Color BorderHighlightColor,
    double CornerRadius,
    double BorderThickness,
    string DisplayFontFamily,
    string MonoFontFamily)
{
    public Brush CanvasBrush => Freeze(CanvasColor);
    public Brush SurfaceBrush => Freeze(SurfaceColor);
    public Brush ElevatedBrush => Freeze(ElevatedColor);
    public Brush AccentBrush => Freeze(AccentColor);
    public Brush AccentSecondaryBrush => Freeze(AccentSecondaryColor);
    public Brush InkBrush => Freeze(InkColor);
    public Brush TextPrimaryBrush => Freeze(TextPrimaryColor);
    public Brush TextMutedBrush => Freeze(TextMutedColor);
    public Brush BorderBrush => Freeze(BorderColor);
    public Brush BorderHighlightBrush => Freeze(BorderHighlightColor);

    public int ToDwmBorderColorRef() =>
        (BorderHighlightColor.B << 16) | (BorderHighlightColor.G << 8) | BorderHighlightColor.R;

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

public static class UiSkinVisualTokens
{
    public static UiSkinPaletteTokens ResolveCurrent(Settings? settingsOverride = null, byte surfaceAlpha = 235)
    {
        var settings = settingsOverride
            ?? (Application.Current as App)?.GetActiveSettingsOrDefault()
            ?? new Settings();
        bool isLight = ThemeService.ResolveApplicationTheme(settings.ThemeMode) == ApplicationTheme.Light;
        return Resolve(settings.UiStyle, settings.ThemePalette, isLight, surfaceAlpha);
    }

    public static Brush FreezeAlpha(Color baseColor, byte alpha)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
        brush.Freeze();
        return brush;
    }

    public static UiSkinPaletteTokens Resolve(UiStyle skin, ThemePalette palette, bool isLight, byte surfaceAlpha = 235)
    {
        (uint accentRgb, uint accentSecRgb, uint inkRgb, uint darkCanvasRgb, uint lightCanvasRgb) = palette switch
        {
            ThemePalette.ArcticSlate => (0x38BDF8u, 0x818CF8u, 0x061923u, 0x0B1319u, 0xEFF5F9u),
            ThemePalette.SakuraInk => (0xF472B6u, 0xC084FCu, 0x2B0C1Du, 0x160E16u, 0xFAF2F6u),
            ThemePalette.EmeraldTerminal => (0x34D399u, 0x22D3EEu, 0x052218u, 0x0A1512u, 0xEEF7F3u),
            ThemePalette.DaylightPaper => (0xF59E0Bu, 0xFB7185u, 0x271A07u, 0x17130Eu, 0xF7F3EAu),
            ThemePalette.Monochrome => (0xF4F4F4u, 0xA3A3A3u, 0x0A0A0Au, 0x0A0A0Au, 0xF5F5F5u),
            _ => (0x8B5CF6u, 0x38BDF8u, 0x140E2Bu, 0x0B0C14u, 0xF3F2FAu)
        };

        if (isLight)
        {
            accentRgb = palette switch
            {
                ThemePalette.ArcticSlate => 0x0284C7u,
                ThemePalette.SakuraInk => 0xDB2777u,
                ThemePalette.EmeraldTerminal => 0x059669u,
                ThemePalette.DaylightPaper => 0xB45309u,
                ThemePalette.Monochrome => 0x141414u,
                _ => 0x5B21B6u
            };
            inkRgb = 0xFFFFFFu;
        }

        uint canvasRgb = isLight ? lightCanvasRgb : darkCanvasRgb;
        Color canvas = FromRgb(canvasRgb, 255);
        Color accent = FromRgb(accentRgb, 255);
        Color accentSec = FromRgb(accentSecRgb, 255);
        Color ink = FromRgb(inkRgb, 255);

        byte effectiveAlpha = skin switch
        {
            UiStyle.AtelierEditorial => (byte)Math.Max(238, (int)surfaceAlpha),
            UiStyle.LiquidSpatial => (byte)Math.Clamp((int)surfaceAlpha - 15, 165, 245),
            _ => (byte)Math.Clamp((int)surfaceAlpha, 185, 248)
        };

        bool isMonochrome = palette == ThemePalette.Monochrome;

        Color surface = isMonochrome
            ? (isLight
                ? Color.FromArgb(effectiveAlpha, 252, 252, 252)
                : Color.FromArgb(effectiveAlpha, 18, 18, 18))
            : skin switch
            {
                UiStyle.AtelierEditorial => isLight
                    ? Color.FromArgb(effectiveAlpha, 252, 251, 248)
                    : Color.FromArgb(effectiveAlpha, 14, 15, 19),
                UiStyle.LiquidSpatial => isLight
                    ? Color.FromArgb(effectiveAlpha, 255, 255, 255)
                    : Color.FromArgb(effectiveAlpha, 24, 27, 40),
                _ => isLight
                    ? Color.FromArgb(effectiveAlpha, 249, 250, 255)
                    : Color.FromArgb(effectiveAlpha, 17, 19, 29)
            };

        Color elevated = isMonochrome
            ? (isLight
                ? Color.FromArgb(248, 255, 255, 255)
                : Color.FromArgb(245, 28, 28, 28))
            : isLight
                ? Color.FromArgb(245, 255, 255, 255)
                : Color.FromArgb(242, (byte)Math.Min(255, surface.R + 12), (byte)Math.Min(255, surface.G + 14), (byte)Math.Min(255, surface.B + 20));

        Color textPrimary = isMonochrome
            ? (isLight ? Color.FromRgb(18, 18, 18) : Color.FromRgb(245, 245, 245))
            : (isLight ? Color.FromRgb(17, 24, 39) : Color.FromRgb(244, 246, 252));
        Color textMuted = isMonochrome
            ? (isLight ? Color.FromArgb(195, 82, 82, 82) : Color.FromArgb(195, 163, 163, 163))
            : (isLight ? Color.FromArgb(185, 55, 65, 81) : Color.FromArgb(190, 176, 186, 208));

        Color border = isMonochrome
            ? (isLight ? Color.FromArgb(48, 18, 18, 18) : Color.FromArgb(60, 255, 255, 255))
            : skin switch
            {
                UiStyle.AtelierEditorial => isLight
                    ? Color.FromArgb(65, 17, 24, 39)
                    : Color.FromArgb(75, 244, 246, 252),
                UiStyle.LiquidSpatial => Color.FromArgb(isLight ? (byte)110 : (byte)90, accent.R, accent.G, accent.B),
                _ => isLight
                    ? Color.FromArgb(45, 17, 24, 39)
                    : Color.FromArgb(52, 255, 255, 255)
            };

        Color borderHighlight = Color.FromArgb(255, accent.R, accent.G, accent.B);

        double cornerRadius = skin switch
        {
            UiStyle.AtelierEditorial => 2.0,
            UiStyle.LiquidSpatial => 22.0,
            _ => 14.0
        };

        double borderThickness = skin == UiStyle.AtelierEditorial ? 1.5 : 1.0;

        string displayFont = skin == UiStyle.AtelierEditorial
            ? "Segoe UI Variable Display, Bahnschrift, Segoe UI"
            : "Segoe UI Variable Display, Segoe UI, Microsoft JhengHei UI";

        return new UiSkinPaletteTokens(
            skin,
            palette,
            isLight,
            canvas,
            surface,
            elevated,
            accent,
            accentSec,
            ink,
            textPrimary,
            textMuted,
            border,
            borderHighlight,
            cornerRadius,
            borderThickness,
            displayFont,
            "Cascadia Code, Consolas, Courier New");
    }

    public static void ApplyWindowFrameChrome(Window window, UiStyle skin, ThemePalette palette, bool isLight)
    {
        if (window == null) return;

        try
        {
            nint hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == nint.Zero) return;

            var tokens = Resolve(skin, palette, isLight);
            int darkMode = isLight ? 0 : 1;
            _ = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));

            int cornerPref = skin == UiStyle.AtelierEditorial
                ? Dwmapi.DWMWCP_DONOTROUND
                : Dwmapi.DWMWCP_ROUND;
            _ = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));

            int borderColorRef = tokens.ToDwmBorderColorRef();
            _ = Dwmapi.DwmSetWindowAttribute(hwnd, Dwmapi.DWMWA_BORDER_COLOR, ref borderColorRef, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows 10 builds lacking Win11 DWM attributes.
        }
    }

    public static Color FromRgb(uint rgb, byte alpha) =>
        Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}
