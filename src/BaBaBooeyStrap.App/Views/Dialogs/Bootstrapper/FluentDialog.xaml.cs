using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.App.Views.Dialogs.Bootstrapper;

public partial class FluentDialog : Window, IBootstrapperDialog
{
    private bool _closingProgrammatically;
    private AnimationIntensity _animationIntensity;

    public BootstrapperDialogViewModel ViewModel { get; }

    public string Message
    {
        get => ViewModel.Message;
        set => ViewModel.Message = value;
    }

    public bool CancelEnabled
    {
        get => ViewModel.CancelEnabled;
        set => ViewModel.CancelEnabled = value;
    }

    public event EventHandler? CancelRequested;

    public FluentDialog(
        BootstrapperDialogViewModel viewModel,
        bool useAeroBackdrop = false,
        UiStyle skin = UiStyle.ObsidianFlow,
        ThemePalette palette = ThemePalette.ObsidianIndigo,
        bool isLight = false,
        AnimationIntensity animationIntensity = AnimationIntensity.Showcase)
    {
        ViewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _animationIntensity = animationIntensity;
        DataContext = ViewModel;
        InitializeComponent();

        ApplySkinVisuals(skin, palette, isLight, useAeroBackdrop);

        Loaded += (_, _) => PlayEntranceAnimation();
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && HasButtonAncestor(source))
            {
                return;
            }

            try
            {
                DragMove();
            }
            catch
            {
            }
        };

        ViewModel.CancelRequested += (_, _) => CancelRequested?.Invoke(this, EventArgs.Empty);
        Closing += (_, e) => BootstrapperDialogHelper.HandleClosing(_closingProgrammatically, ViewModel, e);
    }

    internal void ApplySkinVisuals(UiStyle skin, ThemePalette palette, bool isLight, bool useAeroBackdrop)
    {
        byte alpha = useAeroBackdrop ? (byte)222 : (byte)244;
        var tokens = UiSkinVisualTokens.Resolve(skin, palette, isLight, alpha);

        RootShell.Background = tokens.SurfaceBrush;
        RootShell.BorderBrush = skin == UiStyle.LiquidSpatial ? tokens.BorderHighlightBrush : tokens.BorderBrush;
        RootShell.BorderThickness = new Thickness(tokens.BorderThickness);
        RootShell.CornerRadius = new CornerRadius(tokens.CornerRadius);
        RootShell.Effect = skin == UiStyle.AtelierEditorial ? null : RootShadow;
        RootShadow.Opacity = isLight ? 0.2 : 0.48;

        TopAccentBar.Background = new LinearGradientBrush(tokens.AccentColor, tokens.AccentSecondaryColor, 0);
        TopAccentBar.CornerRadius = new CornerRadius(tokens.CornerRadius, tokens.CornerRadius, 0, 0);
        TopAccentBar.Height = skin == UiStyle.AtelierEditorial ? 3 : 2.5;

        double iconRadius = skin == UiStyle.AtelierEditorial ? 2 : (skin == UiStyle.LiquidSpatial ? 16 : 11);
        IconBadge.CornerRadius = new CornerRadius(iconRadius);
        IconBadge.Background = tokens.ElevatedBrush;
        IconBadge.BorderBrush = tokens.BorderBrush;

        SkinBadgeText.Visibility = skin == UiStyle.AtelierEditorial ? Visibility.Visible : Visibility.Collapsed;
        SkinBadgeText.Foreground = tokens.AccentBrush;
        SkinBadgeText.FontFamily = new FontFamily(tokens.MonoFontFamily);

        TitleText.Foreground = tokens.TextPrimaryBrush;
        TitleText.FontFamily = new FontFamily(tokens.DisplayFontFamily);
        MessageText.Foreground = tokens.TextMutedBrush;
        PackageText.Foreground = tokens.TextMutedBrush;

        SplashProgressBar.Foreground = new LinearGradientBrush(tokens.AccentColor, tokens.AccentSecondaryColor, 0);
        SplashProgressBar.Background = isLight
            ? new SolidColorBrush(Color.FromArgb(30, 0, 0, 0))
            : new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));

        CancelButton.Foreground = tokens.TextPrimaryBrush;
        CancelButton.Background = tokens.ElevatedBrush;
        CancelButton.BorderBrush = tokens.BorderBrush;
    }

    private void PlayEntranceAnimation()
    {
        if (_animationIntensity == AnimationIntensity.Reduced || !SystemParameters.ClientAreaAnimation)
        {
            RootScale.ScaleX = 1;
            RootScale.ScaleY = 1;
            RootShell.Opacity = 1;
            return;
        }

        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        RootShell.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    public void SetProgress(double value, double max, bool indeterminate) =>
        ViewModel.UpdateProgress(value, max, indeterminate);

    public void ShowBootstrapper() =>
        BootstrapperDialogHelper.DispatchIfAlive(this, Show);

    public void CloseBootstrapper() =>
        BootstrapperDialogHelper.DispatchIfAlive(this, () =>
        {
            _closingProgrammatically = true;
            Close();
        });

    private static bool HasButtonAncestor(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}
