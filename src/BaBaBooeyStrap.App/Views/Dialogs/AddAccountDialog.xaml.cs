using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Roblox;
using Microsoft.Web.WebView2.Core;
using FontFamily = System.Windows.Media.FontFamily;

namespace BaBaBooeyStrap.App.Views.Dialogs;

public partial class AddAccountDialog : Window
{
    private const string RobloxLoginUrl = "https://www.roblox.com/login";
    private const string RobloxRootUrl = "https://www.roblox.com";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";

    private readonly bool _isUpdateMode;
    private string? _webViewUserDataFolder;
    private DispatcherTimer? _cookiePollTimer;
    private CancellationTokenSource? _verifyCts;
    private EventHandler? _pollTickHandler;
    private bool _webViewInitialized;
    private bool _webViewInitAttempted;
    private bool _isVerifyingWebCookie;
    private bool _dialogClosed;
    private string? _lastRejectedCookie;

    public RobloxAccount? CreatedAccount { get; private set; }

    public AddAccountDialog(string? existingUsername = null, string? existingNotes = null)
    {
        _isUpdateMode = !string.IsNullOrWhiteSpace(existingUsername);

        InitializeComponent();
        ApplySkinTokens();

        if (_isUpdateMode)
        {
            string updateTitle = LocalizationService.Instance.Format("Str_AddAccount_UpdateTitleFormat", existingUsername!);
            Title = updateTitle;
            HeaderTitleText.Text = updateTitle;
            LoginTabControl.SelectedItem = WebLoginTab;
            StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_WebInitialStatus");
        }
        else
        {
            LoginTabControl.SelectedItem = WebLoginTab;
            StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_WebInitialStatus");
        }

        if (!string.IsNullOrWhiteSpace(existingNotes))
        {
            NotesBox.Text = existingNotes;
        }

        SourceInitialized += (_, _) =>
        {
            var tokens = UiSkinVisualTokens.ResolveCurrent();
            UiSkinVisualTokens.ApplyWindowFrameChrome(this, tokens.Skin, tokens.Palette, tokens.IsLight);
        };
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void ApplySkinTokens()
    {
        var tokens = UiSkinVisualTokens.ResolveCurrent();
        double r = Math.Max(4, tokens.CornerRadius * 0.5);

        Background = tokens.CanvasBrush;
        Foreground = tokens.TextPrimaryBrush;
        RootHostBorder.Background = tokens.CanvasBrush;
        RootHostBorder.BorderBrush = tokens.BorderBrush;
        RootHostBorder.BorderThickness = new Thickness(tokens.BorderThickness);

        HeaderBorder.Background = UiSkinVisualTokens.FreezeAlpha(tokens.SurfaceColor, 240);
        HeaderBorder.BorderBrush = tokens.BorderBrush;

        FooterBorder.Background = UiSkinVisualTokens.FreezeAlpha(tokens.SurfaceColor, 235);
        FooterBorder.BorderBrush = tokens.BorderBrush;

        var displayFont = new FontFamily(tokens.DisplayFontFamily);
        HeaderTitleText.FontFamily = displayFont;
        HeaderTitleText.Foreground = tokens.TextPrimaryBrush;
        CloseIconButton.Foreground = tokens.TextMutedBrush;

        WebFrameBorder.CornerRadius = new CornerRadius(r);
        WebFrameBorder.BorderBrush = tokens.BorderBrush;
        WebViewFallbackPanel.Background = tokens.SurfaceBrush;
        WebLoadingText.Foreground = tokens.TextMutedBrush;
        WebViewMissingTitleText.Foreground = tokens.TextPrimaryBrush;
        WebViewFallbackDetailText.Foreground = tokens.TextMutedBrush;

        CookieLabelText.Foreground = tokens.TextPrimaryBrush;
        CookieHintText.Foreground = tokens.TextMutedBrush;
        NotesLabelText.Foreground = tokens.TextPrimaryBrush;
        StatusText.Foreground = tokens.TextMutedBrush;

        VerifyAddButton.Background = tokens.AccentBrush;
        VerifyAddButton.Foreground = tokens.InkBrush;
        SwitchManualBtn.Background = tokens.AccentBrush;
        SwitchManualBtn.Foreground = tokens.InkBrush;

        var secBg = UiSkinVisualTokens.FreezeAlpha(tokens.TextPrimaryColor, 18);
        CancelBtn.Background = secBg;
        CancelBtn.BorderBrush = tokens.BorderBrush;
        CancelBtn.Foreground = tokens.TextPrimaryBrush;
        DownloadWebViewBtn.Background = secBg;
        DownloadWebViewBtn.BorderBrush = tokens.BorderBrush;
        DownloadWebViewBtn.Foreground = tokens.TextPrimaryBrush;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try { DragMove(); } catch { }
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            UpdateFooterForSelectedTab();
            if (LoginTabControl.SelectedItem == ManualCookieTab)
            {
                CookieBox.Focus();
            }
            else
            {
                await EnsureWebViewInitializedAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("AddAccountDialog.OnLoaded", ex);
        }
    }

    private async void LoginTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        try
        {
            if (!IsLoaded || !ReferenceEquals(e.Source, LoginTabControl))
            {
                return;
            }

            UpdateFooterForSelectedTab();

            if (LoginTabControl.SelectedItem == WebLoginTab)
            {
                StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_WebInitialStatus");
                await EnsureWebViewInitializedAsync();
            }
            else if (LoginTabControl.SelectedItem == ManualCookieTab)
            {
                StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_InitialStatus");
                CookieBox.Focus();
            }
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("AddAccountDialog.SelectionChanged", ex);
        }
    }

    private void UpdateFooterForSelectedTab()
    {
        bool manualSelected = LoginTabControl.SelectedItem == ManualCookieTab;
        VerifyAddButton.Visibility = manualSelected ? Visibility.Visible : Visibility.Collapsed;
        VerifyAddButton.IsDefault = manualSelected;
    }

    private async Task EnsureWebViewInitializedAsync()
    {
        if (_webViewInitAttempted || _dialogClosed)
        {
            return;
        }

        _webViewInitAttempted = true;
        WebLoginLoadingOverlay.Visibility = Visibility.Visible;
        WebViewFallbackPanel.Visibility = Visibility.Collapsed;

        string? profileFolder = null;
        try
        {
            profileFolder = Path.Combine(
                Paths.Current.Temp,
                "BaBaBooeyStrap",
                "WebViewLogin",
                Guid.NewGuid().ToString("N"));
            _webViewUserDataFolder = profileFolder;
            Directory.CreateDirectory(profileFolder);

            var environment = await CoreWebView2Environment.CreateAsync(null, profileFolder);
            if (_dialogClosed)
            {
                ScheduleFolderCleanup(profileFolder);
                return;
            }

            var controllerOptions = environment.CreateCoreWebView2ControllerOptions();
            controllerOptions.IsInPrivateModeEnabled = true;

            await LoginWebView.EnsureCoreWebView2Async(environment, controllerOptions);
            if (_dialogClosed)
            {
                try { LoginWebView.CoreWebView2?.CookieManager?.DeleteAllCookies(); } catch { }
                try { LoginWebView.Dispose(); } catch { }
                ScheduleFolderCleanup(profileFolder);
                return;
            }

            _webViewInitialized = true;
            LoginWebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
            LoginWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            LoginWebView.CoreWebView2.NavigationCompleted += CoreWebView2_NavigationCompleted;

            LoginWebView.Source = new Uri(RobloxLoginUrl);

            _cookiePollTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _pollTickHandler = async (_, _) =>
            {
                try
                {
                    await TryCaptureRobloxCookieAsync();
                }
                catch (Exception ex)
                {
                    Logger.ExceptionStatic("AddAccountDialog.CookiePollTick", ex);
                }
            };
            _cookiePollTimer.Tick += _pollTickHandler;
            _cookiePollTimer.Start();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (!_dialogClosed)
            {
                ShowWebViewFallback(LocalizationService.Instance.GetString("Str_AddAccount_WebViewMissingDesc"));
            }
            if (_dialogClosed && !string.IsNullOrWhiteSpace(profileFolder))
            {
                ScheduleFolderCleanup(profileFolder);
            }
        }
        catch (COMException ex) when (_dialogClosed && ex.HResult == unchecked((int)0x80004004))
        {
            Logger.DebugStatic("AddAccountDialog.EnsureWebViewInitializedAsync", "WebView2 initialization aborted because dialog closed.");
            if (!string.IsNullOrWhiteSpace(profileFolder))
            {
                ScheduleFolderCleanup(profileFolder);
            }
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("AddAccountDialog.EnsureWebViewInitializedAsync", ex);
            if (!_dialogClosed)
            {
                ShowWebViewFallback(LocalizationService.Instance.Format("Str_AddAccount_WebViewInitFailedFormat", ex.Message));
            }
            if (_dialogClosed && !string.IsNullOrWhiteSpace(profileFolder))
            {
                ScheduleFolderCleanup(profileFolder);
            }
        }
    }

    private void ShowWebViewFallback(string detailText)
    {
        if (_dialogClosed) return;
        WebLoginLoadingOverlay.Visibility = Visibility.Collapsed;
        WebViewFallbackDetailText.Text = detailText;
        WebViewFallbackPanel.Visibility = Visibility.Visible;
        StatusText.Text = detailText;
    }

    private async void CoreWebView2_NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        try
        {
            if (_dialogClosed) return;
            WebLoginLoadingOverlay.Visibility = Visibility.Collapsed;
            await TryCaptureRobloxCookieAsync();
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("AddAccountDialog.NavigationCompleted", ex);
        }
    }

    private async Task TryCaptureRobloxCookieAsync()
    {
        if (_dialogClosed || !_webViewInitialized || _isVerifyingWebCookie || LoginWebView.CoreWebView2 == null)
        {
            return;
        }

        try
        {
            var cookies = await LoginWebView.CoreWebView2.CookieManager.GetCookiesAsync(RobloxRootUrl);
            var securityCookie = cookies.FirstOrDefault(c =>
                string.Equals(c.Name, ".ROBLOSECURITY", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(c.Value));

            if (securityCookie == null)
            {
                return;
            }

            string cookieValue = securityCookie.Value.Trim();
            if (string.Equals(cookieValue, _lastRejectedCookie, StringComparison.Ordinal))
            {
                return;
            }

            _isVerifyingWebCookie = true;
            _cookiePollTimer?.Stop();

            await VerifyAndCompleteAsync(cookieValue, isFromWebView: true);
        }
        catch (Exception ex)
        {
            Logger.DebugStatic("AddAccountDialog.TryCaptureCookie", ex.Message);
            _isVerifyingWebCookie = false;
        }
    }

    private async void VerifyAdd_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string cookie = RobloxAuthService.NormalizeCookie(CookieBox.Password);
            if (string.IsNullOrWhiteSpace(cookie))
            {
                StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_EmptyCookieError");
                return;
            }

            await VerifyAndCompleteAsync(cookie, isFromWebView: false);
        }
        catch (Exception ex)
        {
            Logger.ExceptionStatic("AddAccountDialog.VerifyAdd_Click", ex);
        }
    }

    private async Task VerifyAndCompleteAsync(string cookie, bool isFromWebView)
    {
        cookie = RobloxAuthService.NormalizeCookie(cookie);
        if (string.IsNullOrWhiteSpace(cookie))
        {
            StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_EmptyCookieError");
            if (isFromWebView)
            {
                _isVerifyingWebCookie = false;
                _cookiePollTimer?.Start();
            }
            return;
        }

        _verifyCts?.Cancel();
        _verifyCts?.Dispose();
        _verifyCts = new CancellationTokenSource();
        var ct = _verifyCts.Token;

        SetVerificationInputsLocked(true);
        VerifyProgressRing.Visibility = Visibility.Visible;
        StatusText.Text = LocalizationService.Instance.GetString("Str_AddAccount_VerifyingStatus");

        try
        {
            using var auth = new RobloxAuthService();
            var user = await auth.GetAuthenticatedUserAsync(cookie, ct);
            if (_dialogClosed) return;

            if (isFromWebView)
            {
                try { LoginWebView.CoreWebView2?.CookieManager?.DeleteAllCookies(); } catch { }
            }

            CreatedAccount = new RobloxAccount
            {
                UserId = user.Id,
                Username = user.Name,
                DisplayName = user.DisplayName,
                Cookie = cookie,
                Notes = NotesBox.Text.Trim(),
                CreatedAt = DateTimeOffset.UtcNow
            };

            DialogResult = true;
            Close();
        }
        catch (OperationCanceledException) when (_dialogClosed || ct.IsCancellationRequested)
        {
            // Dialog closed or superseded
        }
        catch (Exception ex)
        {
            if (_dialogClosed) return;

            VerifyProgressRing.Visibility = Visibility.Collapsed;
            StatusText.Text = LocalizationService.Instance.Format("Str_AddAccount_FailedFormat", ex.Message);
            SetVerificationInputsLocked(false);

            if (isFromWebView)
            {
                _lastRejectedCookie = cookie;
                _isVerifyingWebCookie = false;
                _cookiePollTimer?.Start();
            }
        }
    }

    private void SetVerificationInputsLocked(bool locked)
    {
        VerifyAddButton.IsEnabled = !locked;
        CookieBox.IsEnabled = !locked;
        NotesBox.IsEnabled = !locked;
        LoginTabControl.IsEnabled = !locked;
    }

    private void SwitchToManualTab_Click(object sender, RoutedEventArgs e)
    {
        LoginTabControl.SelectedItem = ManualCookieTab;
    }

    private void DownloadWebView2_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(WebView2DownloadUrl) { UseShellExecute = true });
        }
        catch { }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _dialogClosed = true;
        Loaded -= OnLoaded;
        Closed -= OnClosed;

        try
        {
            _verifyCts?.Cancel();
            _verifyCts?.Dispose();
            _verifyCts = null;
        }
        catch { }

        if (_cookiePollTimer != null)
        {
            _cookiePollTimer.Stop();
            if (_pollTickHandler != null)
            {
                _cookiePollTimer.Tick -= _pollTickHandler;
                _pollTickHandler = null;
            }
            _cookiePollTimer = null;
        }

        try
        {
            CookieBox.Password = string.Empty;
        }
        catch { }

        try
        {
            if (_webViewInitialized && LoginWebView.CoreWebView2 != null)
            {
                LoginWebView.CoreWebView2.NavigationCompleted -= CoreWebView2_NavigationCompleted;
                try { LoginWebView.CoreWebView2.CookieManager?.DeleteAllCookies(); } catch { }
            }
            LoginWebView.Dispose();
        }
        catch { }

        string? folderToDelete = _webViewUserDataFolder;
        if (!string.IsNullOrWhiteSpace(folderToDelete))
        {
            ScheduleFolderCleanup(folderToDelete);
        }
    }

    private static void ScheduleFolderCleanup(string folderToDelete)
    {
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 8; i++)
            {
                try
                {
                    if (Directory.Exists(folderToDelete))
                    {
                        Directory.Delete(folderToDelete, recursive: true);
                    }
                    break;
                }
                catch
                {
                    await Task.Delay(350);
                }
            }
        });
    }

    internal static void CleanupOrphanedWebViewProfiles(string tempRoot)
    {
        if (string.IsNullOrWhiteSpace(tempRoot)) return;
        string webViewLoginRoot = Path.Combine(tempRoot, "BaBaBooeyStrap", "WebViewLogin");
        try
        {
            if (!Directory.Exists(webViewLoginRoot)) return;
            foreach (string dir in Directory.GetDirectories(webViewLoginRoot))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch { }
            }
        }
        catch { }
    }
}
