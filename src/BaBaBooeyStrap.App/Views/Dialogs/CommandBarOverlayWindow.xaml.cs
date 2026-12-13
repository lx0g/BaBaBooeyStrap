using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.App.Views.Dialogs;

public sealed class CommandBarActionCallbacks
{
    public Action? QuickSwitcher { get; init; }
    public Action? NextWindow { get; init; }
    public Action? TileGrid { get; init; }
    public Action<nint>? ToggleMute { get; init; }
    public Action<nint>? ToggleBorderless { get; init; }
    public Action<nint>? ToggleEcoQoS { get; init; }
    public Action? StartStopwatch { get; init; }
    public Action? ToggleHud { get; init; }
    public Func<nint, bool>? RestoreFocus { get; init; }
}

public partial class CommandBarOverlayWindow : Window
{
    private readonly CommandBarActionCallbacks _callbacks;
    private nint _targetHwnd;
    private bool _focusRestored;
    private AnimationIntensity _animationIntensity = AnimationIntensity.Showcase;

    public CommandBarOverlayWindow()
        : this(new CommandBarActionCallbacks(), nint.Zero)
    {
    }

    public CommandBarOverlayWindow(
        CommandBarActionCallbacks callbacks,
        nint targetHwnd = 0,
        UiStyle skin = UiStyle.ObsidianFlow,
        ThemePalette palette = ThemePalette.ObsidianIndigo,
        bool isLight = false,
        AnimationIntensity animationIntensity = AnimationIntensity.Showcase)
    {
        _callbacks = callbacks ?? throw new ArgumentNullException(nameof(callbacks));
        _targetHwnd = targetHwnd;
        InitializeComponent();
        ApplySkin(skin, palette, isLight, animationIntensity);
        Loaded += (_, _) => PlayEntranceAnimation();
    }

    public nint TargetHwnd
    {
        get => _targetHwnd;
        set
        {
            _targetHwnd = value;
            _focusRestored = false;
        }
    }

    public void ApplySkin(UiStyle skin, ThemePalette palette, bool isLight, AnimationIntensity animationIntensity = AnimationIntensity.Showcase)
    {
        _animationIntensity = animationIntensity;
        var tokens = UiSkinVisualTokens.Resolve(skin, palette, isLight, 240);

        Foreground = tokens.TextPrimaryBrush;
        RootCard.Background = tokens.SurfaceBrush;
        RootCard.BorderBrush = skin == UiStyle.LiquidSpatial ? tokens.BorderHighlightBrush : tokens.BorderBrush;
        RootCard.BorderThickness = new Thickness(tokens.BorderThickness);
        RootCard.CornerRadius = new CornerRadius(tokens.CornerRadius);
        RootCard.Effect = skin == UiStyle.AtelierEditorial ? null : RootShadow;
        RootShadow.Opacity = isLight ? 0.22 : 0.52;

        TopAccentStrip.Background = new LinearGradientBrush(tokens.AccentColor, tokens.AccentSecondaryColor, 0);
        TopAccentStrip.CornerRadius = new CornerRadius(tokens.CornerRadius, tokens.CornerRadius, 0, 0);
        TopAccentStrip.Height = skin == UiStyle.AtelierEditorial ? 3 : 2;

        HeaderTitleText.Foreground = tokens.TextPrimaryBrush;
        HeaderTitleText.FontFamily = new FontFamily(tokens.DisplayFontFamily);
        HeaderSubtitleText.Foreground = tokens.TextMutedBrush;
        FooterHintText.Foreground = tokens.TextMutedBrush;
        if (skin == UiStyle.AtelierEditorial)
        {
            HeaderSubtitleText.FontFamily = new FontFamily(tokens.MonoFontFamily);
            FooterHintText.FontFamily = new FontFamily(tokens.MonoFontFamily);
        }

        CloseButton.Foreground = tokens.TextPrimaryBrush;
        CloseButton.BorderBrush = tokens.BorderBrush;
        CloseButton.Background = tokens.ElevatedBrush;

        double btnCorner = skin == UiStyle.AtelierEditorial ? 2 : (skin == UiStyle.LiquidSpatial ? 14 : 9);
        Button[] actionButtons =
        [
            QuickSwitcherButton,
            NextWindowButton,
            TileGridButton,
            ToggleMuteButton,
            ToggleBorderlessButton,
            ToggleEcoQoSButton,
            StartStopwatchButton,
            ToggleHudButton
        ];
        foreach (var btn in actionButtons)
        {
            btn.Tag = new CornerRadius(btnCorner);
            btn.Foreground = tokens.TextPrimaryBrush;
            btn.BorderBrush = tokens.BorderBrush;
            btn.Background = isLight
                ? new SolidColorBrush(Color.FromArgb(24, tokens.AccentColor.R, tokens.AccentColor.G, tokens.AccentColor.B))
                : new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
        }
    }

    private void PlayEntranceAnimation()
    {
        if (_animationIntensity == AnimationIntensity.Reduced || !SystemParameters.ClientAreaAnimation)
        {
            RootScale.ScaleX = 1;
            RootScale.ScaleY = 1;
            RootCard.Opacity = 1;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(150);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        RootCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    internal bool RestoreTargetFocus()
    {
        if (_focusRestored || _targetHwnd == nint.Zero)
        {
            return false;
        }

        _focusRestored = true;
        if (_callbacks.RestoreFocus != null)
        {
            return _callbacks.RestoreFocus(_targetHwnd);
        }

        if (!User32.IsWindow(_targetHwnd))
        {
            return false;
        }

        if (User32.IsIconic(_targetHwnd))
        {
            User32.ShowWindow(_targetHwnd, User32.SW_RESTORE);
        }

        return User32.SetForegroundWindow(_targetHwnd);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithFocusRestore();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseWithFocusRestore();

    internal void CloseWithFocusRestore()
    {
        Close();
        RestoreTargetFocus();
    }

    private void ExecuteAction(Action? action, bool restoreFocusAfter)
    {
        if (restoreFocusAfter)
        {
            CloseWithFocusRestore();
        }
        else
        {
            _focusRestored = true;
            Close();
        }

        action?.Invoke();
    }

    private void QuickSwitcher_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(_callbacks.QuickSwitcher, restoreFocusAfter: false);

    private void NextWindow_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(_callbacks.NextWindow, restoreFocusAfter: false);

    private void TileGrid_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(_callbacks.TileGrid, restoreFocusAfter: true);

    private void ToggleMute_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(() => _callbacks.ToggleMute?.Invoke(_targetHwnd), restoreFocusAfter: true);

    private void ToggleBorderless_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(() => _callbacks.ToggleBorderless?.Invoke(_targetHwnd), restoreFocusAfter: true);

    private void ToggleEcoQoS_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(() => _callbacks.ToggleEcoQoS?.Invoke(_targetHwnd), restoreFocusAfter: true);

    private void StartStopwatch_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(_callbacks.StartStopwatch, restoreFocusAfter: true);

    private void ToggleHud_Click(object sender, RoutedEventArgs e) =>
        ExecuteAction(_callbacks.ToggleHud, restoreFocusAfter: true);
}
