using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using BaBaBooeyStrap.App.Services;
using FontFamily = System.Windows.Media.FontFamily;

namespace BaBaBooeyStrap.App.Views.Dialogs;

public partial class UpdateAvailableDialog : Window
{
    private readonly AppUpdateInfo _updateInfo;
    private readonly IAppUpdateService _updateService;
    private CancellationTokenSource? _downloadCts;

    public string? SkippedVersion { get; private set; }
    public bool UpdateInstalledNeedsRestart { get; private set; }

    public UpdateAvailableDialog(AppUpdateInfo updateInfo, IAppUpdateService updateService)
    {
        _updateInfo = updateInfo ?? throw new ArgumentNullException(nameof(updateInfo));
        _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));

        InitializeComponent();
        ApplySkinTokens();

        VersionSummaryText.Text = LocalizationService.Instance.Format(
            "Str_Update_VersionSummaryFormat",
            FormatVersion(_updateInfo.CurrentVersion),
            FormatVersion(_updateInfo.LatestVersion));

        ReleaseNotesBox.Text = string.IsNullOrWhiteSpace(_updateInfo.ReleaseNotes)
            ? LocalizationService.Instance.GetString("Str_Update_NoReleaseNotes")
            : _updateInfo.ReleaseNotes;

        bool canAutoInstall = !string.IsNullOrWhiteSpace(_updateInfo.AssetDownloadUrl) &&
                              !string.IsNullOrWhiteSpace(_updateInfo.AssetSha256);
        if (!canAutoInstall)
        {
            UpdateNowButton.Content = LocalizationService.Instance.GetString("Str_Update_OpenDownloadPage");
        }

        Closed += (_, _) =>
        {
            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
            _downloadCts = null;
        };
    }

    private void ApplySkinTokens()
    {
        var tokens = UiSkinVisualTokens.ResolveCurrent();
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
        HeaderTitleText.FontFamily = displayFont;
        HeaderTitleText.Foreground = tokens.TextPrimaryBrush;
        VersionSummaryText.FontFamily = displayFont;
        VersionSummaryText.Foreground = tokens.TextPrimaryBrush;
        ReleaseNotesLabel.Foreground = tokens.TextMutedBrush;
        ProgressStatusText.Foreground = tokens.TextMutedBrush;
        CloseIconButton.Foreground = tokens.TextMutedBrush;

        ReleaseNotesBox.Background = UiSkinVisualTokens.FreezeAlpha(tokens.CanvasColor, 220);
        ReleaseNotesBox.BorderBrush = tokens.BorderBrush;
        ReleaseNotesBox.Foreground = tokens.TextPrimaryBrush;
        DownloadProgressBar.Foreground = tokens.AccentBrush;

        UpdateNowButton.Background = tokens.AccentBrush;
        UpdateNowButton.Foreground = tokens.InkBrush;

        var secBg = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, 18);
        foreach (var btn in new[] { SkipVersionButton, LaterButton, OpenGitHubButton })
        {
            btn.Background = secBg;
            btn.BorderBrush = tokens.BorderBrush;
            btn.Foreground = tokens.TextPrimaryBrush;
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private static string FormatVersion(Version version) =>
        version.Build >= 0 ? version.ToString(3) : version.ToString(2);

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool canAutoInstall = !string.IsNullOrWhiteSpace(_updateInfo.AssetDownloadUrl) &&
                                  !string.IsNullOrWhiteSpace(_updateInfo.AssetSha256);
            if (!canAutoInstall)
            {
                OpenUrlSafe(_updateInfo.HtmlUrl);
                DialogResult = true;
                Close();
                return;
            }

            UpdateNowButton.IsEnabled = false;
            OpenGitHubButton.IsEnabled = false;
            SkipVersionButton.IsEnabled = false;
            DownloadProgressPanel.Visibility = Visibility.Visible;
            ProgressStatusText.Text = LocalizationService.Instance.GetString("Str_Update_Downloading");

            _downloadCts?.Cancel();
            _downloadCts?.Dispose();
            _downloadCts = new CancellationTokenSource();

            var progress = new Progress<double>(ratio =>
            {
                double pct = Math.Clamp(ratio * 100.0, 0.0, 100.0);
                DownloadProgressBar.Value = pct;
                ProgressStatusText.Text = LocalizationService.Instance.Format("Str_Update_DownloadingPctFormat", pct);
            });

            string? result = await _updateService.DownloadAndScheduleInstallAsync(_updateInfo, progress, _downloadCts.Token);
            if (!string.IsNullOrWhiteSpace(result))
            {
                UpdateInstalledNeedsRestart = true;
                DialogResult = true;
                Close();
                return;
            }

            OpenUrlSafe(_updateInfo.HtmlUrl);
            Close();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ProgressStatusText.Text = LocalizationService.Instance.Format("Str_Update_FailedFormat", ex.Message);
            UpdateNowButton.IsEnabled = true;
            OpenGitHubButton.IsEnabled = true;
            SkipVersionButton.IsEnabled = true;
        }
    }

    private void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        OpenUrlSafe(_updateInfo.HtmlUrl);
    }

    private void SkipVersion_Click(object sender, RoutedEventArgs e)
    {
        SkippedVersion = _updateInfo.LatestVersion.ToString();
        DialogResult = false;
        Close();
    }

    private void Later_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        DialogResult = false;
        Close();
    }

    private static void OpenUrlSafe(string? url)
    {
        if (!AppUpdateService.IsAllowedGitHubWebUrl(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch { }
    }
}
