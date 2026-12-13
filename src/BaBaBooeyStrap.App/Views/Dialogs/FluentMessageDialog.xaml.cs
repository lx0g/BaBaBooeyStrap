using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BaBaBooeyStrap.App.Services;
using Wpf.Ui.Controls;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;

namespace BaBaBooeyStrap.App.Views.Dialogs;

public enum FluentDialogResult
{
    Primary,
    Secondary,
    Cancel
}

public enum FluentDialogSeverity
{
    Info,
    Warning,
    Error,
    Question
}

public partial class FluentMessageDialog : Window
{
    private static readonly Brush WarningDarkBrush = FreezeBrush(0xF5, 0x9E, 0x0B);
    private static readonly Brush WarningLightBrush = FreezeBrush(0xB4, 0x53, 0x09);
    private static readonly Brush ErrorBrush = FreezeBrush(0xEF, 0x44, 0x44);

    public FluentDialogResult Result { get; private set; } = FluentDialogResult.Cancel;

    public FluentMessageDialog(
        string title,
        string message,
        FluentDialogSeverity severity,
        string primaryText,
        string? secondaryText = null,
        string? cancelText = null,
        bool isDestructive = false,
        Window? owner = null)
    {
        InitializeComponent();

        Title = title;
        TitleTextBlock.Text = title;
        MessageTextBlock.Text = message;

        var tokens = UiSkinVisualTokens.ResolveCurrent();
        ApplySkinTokens(tokens, severity, isDestructive);

        PrimaryButton.Content = primaryText;
        if (isDestructive)
        {
            PrimaryButton.IsDefault = false;
        }

        if (!string.IsNullOrEmpty(secondaryText))
        {
            SecondaryButton.Content = secondaryText;
            SecondaryButton.Visibility = Visibility.Visible;
        }

        if (!string.IsNullOrEmpty(cancelText))
        {
            CancelButton.Content = cancelText;
            CancelButton.Visibility = Visibility.Visible;
            PrimaryButton.Margin = new Thickness(0, 0, 8, 0);
        }
        else if (SecondaryButton.Visibility == Visibility.Visible)
        {
            SecondaryButton.Margin = new Thickness(0);
        }
        else
        {
            PrimaryButton.Margin = new Thickness(0);
            PrimaryButton.IsCancel = true;
        }

        if (owner != null && owner.IsLoaded && owner.IsVisible)
        {
            Owner = owner;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void ApplySkinTokens(UiSkinPaletteTokens tokens, FluentDialogSeverity severity, bool isDestructive)
    {
        double r = tokens.CornerRadius;
        CardBorder.Background = tokens.SurfaceBrush;
        CardBorder.BorderBrush = tokens.BorderBrush;
        CardBorder.BorderThickness = new Thickness(tokens.BorderThickness);
        CardBorder.CornerRadius = new CornerRadius(r);

        HeaderBorder.Background = UiSkinVisualTokens.FreezeAlpha(tokens.ElevatedColor, 200);
        HeaderBorder.BorderBrush = tokens.BorderBrush;
        HeaderBorder.CornerRadius = new CornerRadius(Math.Max(0, r - 1), Math.Max(0, r - 1), 0, 0);

        FooterBorder.Background = UiSkinVisualTokens.FreezeAlpha(tokens.ElevatedColor, 175);
        FooterBorder.BorderBrush = tokens.BorderBrush;
        FooterBorder.CornerRadius = new CornerRadius(0, 0, Math.Max(0, r - 1), Math.Max(0, r - 1));

        var displayFont = new FontFamily(tokens.DisplayFontFamily);
        TitleTextBlock.FontFamily = displayFont;
        TitleTextBlock.Foreground = tokens.TextPrimaryBrush;
        MessageTextBlock.Foreground = tokens.TextPrimaryBrush;
        CloseIconButton.Foreground = tokens.TextMutedBrush;

        if (isDestructive)
        {
            PrimaryButton.Background = ErrorBrush;
            PrimaryButton.Foreground = Brushes.White;
        }
        else
        {
            PrimaryButton.Background = tokens.AccentBrush;
            PrimaryButton.Foreground = tokens.InkBrush;
        }

        var secBg = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, 18);
        StyleSecondaryButton(SecondaryButton, secBg, tokens.BorderBrush, tokens.TextPrimaryBrush);
        StyleSecondaryButton(CancelButton, secBg, tokens.BorderBrush, tokens.TextPrimaryBrush);

        switch (severity)
        {
            case FluentDialogSeverity.Warning:
                SeverityIcon.Symbol = SymbolRegular.Warning24;
                SeverityIcon.Foreground = tokens.IsLight ? WarningLightBrush : WarningDarkBrush;
                break;
            case FluentDialogSeverity.Error:
                SeverityIcon.Symbol = SymbolRegular.ErrorCircle24;
                SeverityIcon.Foreground = ErrorBrush;
                break;
            case FluentDialogSeverity.Question:
                SeverityIcon.Symbol = SymbolRegular.QuestionCircle24;
                SeverityIcon.Foreground = tokens.AccentBrush;
                break;
            case FluentDialogSeverity.Info:
            default:
                SeverityIcon.Symbol = SymbolRegular.Info24;
                SeverityIcon.Foreground = tokens.AccentBrush;
                break;
        }
    }

    private static void StyleSecondaryButton(Button btn, Brush bg, Brush border, Brush fg)
    {
        btn.Background = bg;
        btn.BorderBrush = border;
        btn.Foreground = fg;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private void PrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        Result = FluentDialogResult.Primary;
        DialogResult = true;
        Close();
    }

    private void SecondaryButton_Click(object sender, RoutedEventArgs e)
    {
        Result = FluentDialogResult.Secondary;
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Result = FluentDialogResult.Cancel;
        DialogResult = false;
        Close();
    }

    private static Brush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
