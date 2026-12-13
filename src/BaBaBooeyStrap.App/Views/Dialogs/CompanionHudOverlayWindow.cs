using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.App.Views.Dialogs;

internal sealed class CompanionHudOverlayWindow : Window
{
    private const int DefaultDockMarginPx = 12;

    private readonly Border _outerShell;
    private readonly Border _topHairline;
    private readonly Border _editorialRail;
    private readonly TextBlock _skinTagText;
    private readonly TextBlock _titleText;
    private readonly TextBlock _metaText;
    private readonly WrapPanel _pillsPanel;
    private readonly Border _autoMutedPill;
    private readonly TextBlock _autoMutedText;
    private readonly Border _ecoQoSPill;
    private readonly TextBlock _ecoQoSText;
    private readonly StackPanel _timersPanel;
    private readonly TranslateTransform _slideTransform;
    private List<string> _displayedLines = new();
    private UiStyle _activeSkin = UiStyle.ObsidianFlow;
    private ThemePalette _activePalette = ThemePalette.ObsidianIndigo;
    private bool _activeIsLight;
    private AnimationIntensity _activeAnimationIntensity = AnimationIntensity.Showcase;
    private bool _allowClose;

    public CompanionHudOverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        IsHitTestVisible = false;

        _skinTagText = new TextBlock
        {
            FontSize = 9.5,
            FontWeight = FontWeights.Bold,
            Text = "COMPANION // LIVE",
            Margin = new Thickness(0, 0, 0, 2),
            Visibility = Visibility.Collapsed
        };

        _titleText = new TextBlock
        {
            Foreground = Brushes.White,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            Text = "Roblox"
        };

        _metaText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(215, 226, 232, 240)),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };

        _autoMutedText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(253, 224, 71)),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _autoMutedPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 4, 6, 0),
            Background = new SolidColorBrush(Color.FromArgb(52, 234, 179, 8)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 234, 179, 8)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _autoMutedText
        };

        _ecoQoSText = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(110, 231, 183)),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        _ecoQoSPill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 2, 6, 2),
            Margin = new Thickness(0, 4, 0, 0),
            Background = new SolidColorBrush(Color.FromArgb(48, 16, 185, 129)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(140, 16, 185, 129)),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed,
            Child = _ecoQoSText
        };

        _pillsPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        _pillsPanel.Children.Add(_autoMutedPill);
        _pillsPanel.Children.Add(_ecoQoSPill);

        _timersPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };

        var body = new StackPanel();
        body.Children.Add(_skinTagText);
        body.Children.Add(_titleText);
        body.Children.Add(_metaText);
        body.Children.Add(_pillsPanel);
        body.Children.Add(_timersPanel);

        _topHairline = new Border
        {
            Height = 2,
            CornerRadius = new CornerRadius(2, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(-12, -8, -12, 8)
        };

        _editorialRail = new Border
        {
            Width = 3,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 10, 0),
            Visibility = Visibility.Collapsed
        };

        var layoutGrid = new Grid();
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layoutGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_editorialRail, 0);
        Grid.SetColumn(body, 1);
        layoutGrid.Children.Add(_editorialRail);
        layoutGrid.Children.Add(body);

        var rootStack = new StackPanel();
        rootStack.Children.Add(_topHairline);
        rootStack.Children.Add(layoutGrid);

        _slideTransform = new TranslateTransform();
        _outerShell = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 22, 24, 34)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(64, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            MaxWidth = 320,
            Padding = new Thickness(12, 8, 12, 8),
            CornerRadius = new CornerRadius(12),
            RenderTransform = _slideTransform,
            Child = rootStack
        };

        Content = _outerShell;
        ApplySkinVisuals(UiStyle.ObsidianFlow, ThemePalette.ObsidianIndigo, isLight: false, AnimationIntensity.Showcase);
    }

    internal IReadOnlyList<string> DisplayedLines => _displayedLines;
    internal int LastDockedX { get; private set; }
    internal int LastDockedY { get; private set; }
    internal int LastDockedWidthPx { get; private set; }
    internal int LastDockedHeightPx { get; private set; }
    internal UiStyle ActiveSkin => _activeSkin;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != nint.Zero)
        {
            long flags = User32.GetWindowLongPtr(hwnd, User32.GWL_EXSTYLE).ToInt64();
            long nextFlags = flags
                | User32.WS_EX_TRANSPARENT
                | User32.WS_EX_NOACTIVATE
                | User32.WS_EX_TOOLWINDOW
                | User32.WS_EX_LAYERED;
            User32.SetWindowLongPtr(hwnd, User32.GWL_EXSTYLE, unchecked((nint)nextFlags));
        }
    }

    internal void ApplySkinVisuals(
        UiStyle skin,
        ThemePalette palette,
        bool isLight,
        AnimationIntensity intensity = AnimationIntensity.Showcase)
    {
        _activeSkin = skin;
        _activePalette = palette;
        _activeIsLight = isLight;
        _activeAnimationIntensity = intensity;

        var tokens = UiSkinVisualTokens.Resolve(skin, palette, isLight, 232);
        _outerShell.Background = tokens.SurfaceBrush;
        _outerShell.BorderBrush = skin == UiStyle.LiquidSpatial
            ? tokens.BorderHighlightBrush
            : tokens.BorderBrush;
        _outerShell.BorderThickness = new Thickness(tokens.BorderThickness);
        _outerShell.CornerRadius = new CornerRadius(tokens.CornerRadius);
        _outerShell.Padding = skin switch
        {
            UiStyle.AtelierEditorial => new Thickness(12, 9, 12, 9),
            UiStyle.LiquidSpatial => new Thickness(15, 10, 15, 10),
            _ => new Thickness(12, 8, 12, 8)
        };

        _outerShell.Effect = skin == UiStyle.AtelierEditorial
            ? null
            : new DropShadowEffect
            {
                BlurRadius = skin == UiStyle.LiquidSpatial ? 18 : 12,
                ShadowDepth = 3,
                Opacity = isLight ? 0.18 : 0.42,
                Color = Colors.Black
            };

        _topHairline.Visibility = skin == UiStyle.ObsidianFlow ? Visibility.Visible : Visibility.Collapsed;
        _topHairline.Background = new LinearGradientBrush(tokens.AccentColor, tokens.AccentSecondaryColor, 0);
        _topHairline.Margin = new Thickness(-12, -8, -12, 7);

        _editorialRail.Visibility = skin == UiStyle.AtelierEditorial ? Visibility.Visible : Visibility.Collapsed;
        _editorialRail.Background = tokens.AccentBrush;

        _skinTagText.Visibility = skin == UiStyle.AtelierEditorial ? Visibility.Visible : Visibility.Collapsed;
        _skinTagText.Foreground = tokens.AccentBrush;
        _skinTagText.FontFamily = new FontFamily(tokens.MonoFontFamily);

        _titleText.Foreground = tokens.TextPrimaryBrush;
        _titleText.FontFamily = new FontFamily(tokens.DisplayFontFamily);
        _metaText.Foreground = tokens.TextMutedBrush;
        _metaText.FontFamily = skin == UiStyle.AtelierEditorial
            ? new FontFamily(tokens.MonoFontFamily)
            : new FontFamily(tokens.DisplayFontFamily);

        double pillRadius = skin == UiStyle.AtelierEditorial ? 2 : (skin == UiStyle.LiquidSpatial ? 10 : 6);
        _autoMutedPill.CornerRadius = new CornerRadius(pillRadius);
        _ecoQoSPill.CornerRadius = new CornerRadius(pillRadius);
    }

    internal static IReadOnlyList<string> BuildDisplayLines(CompanionHudSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var lines = new List<string>();
        string title = !string.IsNullOrWhiteSpace(snapshot.GameName)
            ? snapshot.GameName!
            : snapshot.PlaceId?.ToString() ?? "Roblox";
        if (!string.IsNullOrWhiteSpace(snapshot.AccountSlot))
        {
            title = $"{title} [{snapshot.AccountSlot}]";
        }
        lines.Add(title);

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot.ServerRegion))
        {
            metaParts.Add(snapshot.ServerRegion!);
        }
        if (snapshot.EstimatedPingMs.HasValue)
        {
            metaParts.Add($"{snapshot.EstimatedPingMs.Value} ms");
        }
        metaParts.Add(snapshot.SessionDuration.ToString(@"hh\:mm\:ss"));
        lines.Add(string.Join(" · ", metaParts));

        if (snapshot.IsAutoMuted)
        {
            lines.Add(LocalizationService.Instance.GetString("Str_Companion_AutoMutedPill"));
        }
        if (snapshot.IsEcoQoS)
        {
            lines.Add(LocalizationService.Instance.GetString("Str_Companion_EcoQoSPill"));
        }

        foreach (var timer in snapshot.Timers.Take(3))
        {
            lines.Add($"{timer.Label} · {timer.Remaining:hh\\:mm\\:ss}");
        }

        return lines;
    }

    internal static User32.RECT ComputeDockedBounds(
        User32.RECT targetBounds,
        HudCorner corner,
        int widthPx,
        int heightPx,
        int marginPx = DefaultDockMarginPx)
    {
        int safeWidth = Math.Max(1, widthPx);
        int safeHeight = Math.Max(1, heightPx);
        int x = corner is HudCorner.TopRight or HudCorner.BottomRight
            ? targetBounds.Right - safeWidth - marginPx
            : targetBounds.Left + marginPx;
        int y = corner is HudCorner.BottomRight or HudCorner.BottomLeft
            ? targetBounds.Bottom - safeHeight - marginPx
            : targetBounds.Top + marginPx;

        // Clamp within target window bounds when target is narrower/shorter than HUD + margin.
        if (targetBounds.Width > 0)
        {
            x = Math.Clamp(x, targetBounds.Left, Math.Max(targetBounds.Left, targetBounds.Right - safeWidth));
        }
        if (targetBounds.Height > 0)
        {
            y = Math.Clamp(y, targetBounds.Top, Math.Max(targetBounds.Top, targetBounds.Bottom - safeHeight));
        }

        return new User32.RECT
        {
            Left = x,
            Top = y,
            Right = x + safeWidth,
            Bottom = y + safeHeight
        };
    }

    internal void Refresh(nint target, CompanionSettings settings, CompanionHudSnapshot snapshot) =>
        Refresh(target, settings, snapshot, _activeSkin, _activePalette, _activeIsLight, _activeAnimationIntensity);

    internal void Refresh(
        nint target,
        CompanionSettings settings,
        CompanionHudSnapshot snapshot,
        UiStyle skin,
        ThemePalette palette,
        bool isLight,
        AnimationIntensity animationIntensity)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(snapshot);

        ApplySkinVisuals(skin, palette, isLight, animationIntensity);

        if (!settings.ComplianceAcknowledged ||
            !settings.HudEnabled ||
            target == nint.Zero ||
            !User32.IsWindow(target) ||
            !WindowFocusHighlightOverlay.TryResolveVisibleBounds(target, out var bounds))
        {
            Hide();
            return;
        }

        ApplySnapshotVisuals(settings, snapshot);

        bool wasHidden = !IsVisible;
        if (wasHidden)
        {
            Show();
            PlayEntranceAnimation(settings.HudCorner);
        }

        UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(this);
        int widthPx = Math.Max(1, (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX));
        int heightPx = Math.Max(1, (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
        var docked = ComputeDockedBounds(bounds, settings.HudCorner, widthPx, heightPx);

        LastDockedX = docked.Left;
        LastDockedY = docked.Top;
        LastDockedWidthPx = widthPx;
        LastDockedHeightPx = heightPx;

        nint hwnd = new WindowInteropHelper(this).EnsureHandle();
        User32.SetWindowPos(
            hwnd,
            User32.HWND_TOPMOST,
            docked.Left,
            docked.Top,
            widthPx,
            heightPx,
            User32.SWP_NOACTIVATE | User32.SWP_SHOWWINDOW);
    }

    private void PlayEntranceAnimation(HudCorner corner)
    {
        _slideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        _outerShell.BeginAnimation(OpacityProperty, null);

        if (_activeAnimationIntensity == AnimationIntensity.Reduced || !SystemParameters.ClientAreaAnimation)
        {
            _slideTransform.Y = 0;
            _outerShell.Opacity = 1;
            return;
        }

        double offsetY = corner is HudCorner.BottomLeft or HudCorner.BottomRight ? 6 : -6;
        var duration = TimeSpan.FromMilliseconds(160);
        _slideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(offsetY, 0, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
        _outerShell.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        });
    }

    internal void ApplySnapshotVisuals(CompanionSettings settings, CompanionHudSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(snapshot);

        var tokens = UiSkinVisualTokens.Resolve(_activeSkin, _activePalette, _activeIsLight, 232);
        var lines = BuildDisplayLines(snapshot);
        _displayedLines = lines.ToList();

        _titleText.Text = lines[0];
        _metaText.Text = lines.Count > 1 ? lines[1] : string.Empty;

        string autoMutedLabel = LocalizationService.Instance.GetString("Str_Companion_AutoMutedPill");
        string ecoLabel = LocalizationService.Instance.GetString("Str_Companion_EcoQoSPill");
        _autoMutedText.Text = autoMutedLabel;
        _ecoQoSText.Text = ecoLabel;
        _autoMutedPill.Visibility = snapshot.IsAutoMuted ? Visibility.Visible : Visibility.Collapsed;
        _ecoQoSPill.Visibility = snapshot.IsEcoQoS ? Visibility.Visible : Visibility.Collapsed;
        _pillsPanel.Visibility = snapshot.IsAutoMuted || snapshot.IsEcoQoS ? Visibility.Visible : Visibility.Collapsed;

        _timersPanel.Children.Clear();
        var topTimers = snapshot.Timers.Take(3).ToList();
        foreach (var timer in topTimers)
        {
            _timersPanel.Children.Add(new TextBlock
            {
                Text = $"{timer.Label} · {timer.Remaining:hh\\:mm\\:ss}",
                Foreground = tokens.TextPrimaryBrush,
                FontFamily = _activeSkin == UiStyle.AtelierEditorial
                    ? new FontFamily(tokens.MonoFontFamily)
                    : new FontFamily(tokens.DisplayFontFamily),
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }
        _timersPanel.Visibility = topTimers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Opacity = Math.Clamp(double.IsFinite(settings.HudOpacity) ? settings.HudOpacity : 0.88, 0.15, 1.0);
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }
}
