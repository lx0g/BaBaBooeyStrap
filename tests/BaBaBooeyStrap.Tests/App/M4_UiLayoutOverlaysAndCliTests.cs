using System.Diagnostics;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BaBaBooeyStrap.App;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;

namespace BaBaBooeyStrap.Tests.App;

[Collection("LocalizationSingleton")]
public sealed class M4_UiLayoutOverlaysAndCliTests : IDisposable
{
    private readonly string _tempDir;

    public M4_UiLayoutOverlaysAndCliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"BBBS_M43_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static void AttachSharedResources(FrameworkElement target, string languageTag, ApplicationTheme theme = ApplicationTheme.Dark)
    {
        target.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = theme });
        target.Resources.MergedDictionaries.Add(new ControlsDictionary());
        target.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/BaBaBooeyStrap;component/Resources/Styles/AppResources.xaml", UriKind.Absolute)
        });

        var catalog = LocalizationService.Instance.GetCatalog(languageTag);
        var locDict = new ResourceDictionary();
        foreach (var pair in catalog)
        {
            locDict[pair.Key] = pair.Value;
        }
        target.Resources.MergedDictionaries.Add(locDict);
    }

    private static MainWindowViewModel CreateAuditedViewModel(string baseDir)
    {
        var paths = new PathProvider(baseDir);
        paths.EnsureDirectoriesExist();
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.ReducedMotion = true;
        settingsMgr.Prop.DeveloperMode = true;
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var accountStore = new DpapiAccountStore(paths.AccountsFile);
        accountStore.Upsert(new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "AuditPlayer",
            DisplayName = "Audit Player",
            UserId = 123456,
            Cookie = "dummy",
            IsPrimary = true
        });
        var targetStore = new JoinTargetStore(paths.TargetsFile);
        targetStore.Upsert(new SavedJoinTarget
        {
            Id = Guid.NewGuid(),
            Name = "Classic Crossroads",
            TargetInput = "1818",
            PlaceId = 1818
        });

        var vm = new MainWindowViewModel(
            settingsMgr.Prop,
            accountStore: accountStore,
            paths: paths,
            stateManager: stateMgr,
            robloxStateManager: robloxStateMgr,
            joinTargetStore: targetStore,
            settingsManager: settingsMgr,
            loadSynchronously: true);

        vm.Companion.StartStopwatch("Boss Respawn");
        return vm;
    }

    [Fact]
    public void WebUiHostShell_AndSkinOverlays_PassWpfLayoutAuditor_AcrossSizesDpiAndLanguages()
    {
        StaWpfRunner.Run(() =>
        {
            MainWindow.IsWebUiEmbeddedResourceAvailable().Should().BeTrue();
            using var sandbox = new TestSandboxPaths();
            using var vm = CreateAuditedViewModel(_tempDir);
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);

            foreach (var (language, languageTag, width, height, dpiScale) in new[]
            {
                (AppLanguage.English, LocalizationService.EnglishTag, 720d, 520d, 1.0d),
                (AppLanguage.English, LocalizationService.EnglishTag, 1200d, 780d, 1.25d),
                (AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720d, 520d, 1.5d),
                (AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 1200d, 780d, 1.25d)
            })
            {
                LocalizationService.Instance.ApplyLanguage(language);
                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    vm.WindowIntegrations.CurrentUiStyle = skin;
                    var win = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
                    {
                        Width = width / dpiScale,
                        Height = height / dpiScale,
                        Left = -8000,
                        Top = -8000,
                        ShowActivated = false,
                        ShowInTaskbar = false
                    };
                    AttachSharedResources(win, languageTag);
                    try
                    {
                        var root = (FrameworkElement)win.Content;
                        win.Content = null;
                        try
                        {
                            AttachSharedResources(root, languageTag);
                            var audit = WpfLayoutAuditor.Audit(root, width, height, dpiScale);
                            audit.IsValid.Should().BeTrue(
                                $"MainWindow host ({skin}, {width}x{height}, {dpiScale}x, {languageTag}) failed layout audit");
                        }
                        finally
                        {
                            root.LayoutTransform = Transform.Identity;
                            win.Content = root;
                        }
                    }
                    finally
                    {
                        win.ForceClose();
                    }
                }
            }
        });
    }

    [Theory]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 720, 520, 1.0)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 720, 520, 1.5)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 1200, 780, 1.25)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720, 520, 1.0)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720, 520, 1.5)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 1200, 780, 1.25)]
    public void AllDialogsAndOverlays_PassWpfLayoutAuditor_AcrossSizesDpiAndLanguages(
        AppLanguage language,
        string languageTag,
        double width,
        double height,
        double dpiScale)
    {
        StaWpfRunner.Run(() =>
        {
            LocalizationService.Instance.ApplyLanguage(language);
            var paths = new PathProvider(_tempDir);
            paths.EnsureDirectoriesExist();

            void AuditWindowContent(string label, Window win)
            {
                try
                {
                    var content = (FrameworkElement)win.Content;
                    win.Content = null;
                    AttachSharedResources(content, languageTag);
                    var audit = WpfLayoutAuditor.Audit(content, width, height, dpiScale);
                    if (!audit.IsValid)
                    {
                        string details = string.Join(
                            Environment.NewLine,
                            audit.Violations.Select(v => $"[{v.Category}] {v.ElementDescription}: {v.Message}"));
                        throw new InvalidOperationException(
                            $"{label} failed layout audit at {width}x{height} ({dpiScale:0.##}x, {languageTag}):{Environment.NewLine}{details}");
                    }
                }
                finally
                {
                    if (win is CompanionHudOverlayWindow hudWin)
                        hudWin.ForceClose();
                    else
                        win.Close();
                }
            }

            // 1. FluentMessageDialog (2.0 skinned dialog)
            AuditWindowContent("FluentMessageDialog", new FluentMessageDialog(
                "BaBaBooeyStrap 2.0",
                "Confirm launching Roblox with the active 2.0 profile settings?",
                FluentDialogSeverity.Question,
                "Confirm",
                "Secondary",
                "Cancel")
            {
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            });

            // 2. AddAccountDialog (2.0 skinned WebView2 / Manual Cookie dialog)
            AuditWindowContent("AddAccountDialog", new AddAccountDialog("TestUser", "Main slot")
            {
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            });

            // 3. CommandBarOverlayWindow
            AuditWindowContent("CommandBarOverlayWindow", new CommandBarOverlayWindow(new CommandBarActionCallbacks())
            {
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            });

            // 4. CompanionHudOverlayWindow
            var hud = new CompanionHudOverlayWindow
            {
                Left = -8000,
                Top = -8000
            };
            var snapshot = new CompanionHudSnapshot(
                1818,
                "Classic Crossroads",
                "job-1",
                "Tokyo · AP-East",
                28,
                TimeSpan.FromMinutes(12),
                TimeSpan.FromMinutes(4),
                "MainAccount",
                IsAutoMuted: true,
                IsEcoQoS: true,
                Timers: [new SessionTimerEntry("t1", "Farm Timer", true, TimeSpan.Zero, TimeSpan.FromSeconds(95), true)]);
            hud.ApplySnapshotVisuals(new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true, HudOpacity = 0.9 }, snapshot);
            AuditWindowContent("CompanionHudOverlayWindow", hud);
        });
    }

    [Fact]
    public void ThemePalettes_ThemeModes_AcrylicOpacity_AndReducedMotion_WorkAcrossMatrix()
    {
        StaWpfRunner.Run(() =>
        {
            using var paths = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            settingsMgr.Prop.UseAcrylicBackground = true;
            settingsMgr.Prop.AcrylicBackgroundOpacity = 180;
            var stateMgr = new JsonManager<State>(paths.StateFile);
            var vm = new MainWindowViewModel(settingsMgr.Prop, paths: paths, stateManager: stateMgr);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: paths, skipWebViewInit: true)
            {
                Width = 1040,
                Height = 680,
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            AttachSharedResources(window, LocalizationService.EnglishTag);

            try
            {
                window.Show();
                StaWpfRunner.PumpDispatcher();

                var distinctAccents = new HashSet<Color>();
                foreach (var mode in Enum.GetValues<ThemeMode>())
                {
                    vm.WindowIntegrations.CurrentThemeMode = mode;
                    StaWpfRunner.PumpDispatcher();
                    settingsMgr.Prop.ThemeMode.Should().Be(mode);

                    foreach (var palette in Enum.GetValues<ThemePalette>())
                    {
                        vm.WindowIntegrations.CurrentPalette = palette;
                        StaWpfRunner.PumpDispatcher();
                        settingsMgr.Prop.ThemePalette.Should().Be(palette);
                        var accent = ((SolidColorBrush)window.Resources["WorkspaceAccentBrush"]).Color;
                        distinctAccents.Add(accent);
                    }
                }
                distinctAccents.Count.Should().BeGreaterThanOrEqualTo(5);

                // AcrylicBackgroundOpacity alpha verification
                vm.WindowIntegrations.UseAcrylicBackground = true;
                vm.WindowIntegrations.AcrylicBackgroundOpacity = 142;
                ((SolidColorBrush)window.Resources["WorkspaceCanvasBrush"]).Color.A.Should().Be(142);

                vm.WindowIntegrations.UseAcrylicBackground = false;
                ((SolidColorBrush)window.Resources["WorkspaceCanvasBrush"]).Color.A.Should().Be(255);

                // AnimationIntensity <-> ReducedMotion & UiStyle live sync verification
                vm.WindowIntegrations.CurrentUiStyle = UiStyle.AtelierEditorial;
                settingsMgr.Prop.UiStyle.Should().Be(UiStyle.AtelierEditorial);

                vm.WindowIntegrations.ReducedMotion = true;
                vm.WindowIntegrations.CurrentAnimationIntensity.Should().Be(AnimationIntensity.Reduced);

                vm.WindowIntegrations.ReducedMotion = false;
                vm.WindowIntegrations.CurrentAnimationIntensity.Should().Be(AnimationIntensity.Showcase);
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    [Fact]
    public async Task CompanionBridgeRpc_DrivesCompanionViewModelAndHudSkinsCleanly()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            var paths = new PathProvider(_tempDir);
            paths.EnsureDirectoriesExist();
            var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
            var settings = settingsMgr.Prop;
            var stateMgr = new JsonManager<State>(paths.StateFile);
            var timerService = new SessionTimerService(notesDirectory: Path.Combine(_tempDir, "PlaceNotes"));
            var historyStore = new SessionHistoryStore(Path.Combine(_tempDir, "SessionHistory.json"));
            await historyStore.RecordSessionStartAsync(new SessionHistoryEntry
            {
                SessionId = "s1",
                PlaceId = 1818,
                GameName = "Crossroads",
                AccountUsername = "Tester"
            });

            var httpHandler = new MockHttpMessageHandler();
            httpHandler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
                .RespondWithJson(new
                {
                    nextPageCursor = (string?)null,
                    data = new[]
                    {
                        new { id = "srv-1", playing = 5, maxPlayers = 12, ping = 32, fps = 60.0 }
                    }
                });
            using var roValra = new RoValraService(
                httpHandler.ToHttpClient(),
                new StubPingProbe(22),
                Logger.Current,
                clientLatitude: null,
                clientLongitude: null,
                tcpRttProbe: (_, _, _, _) => Task.FromResult<int?>(22));

            using var vm = new MainWindowViewModel(
                settings,
                paths: paths,
                sessionTimerService: timerService,
                sessionHistoryStore: historyStore,
                roValraService: roValra,
                loadSynchronously: false);
            using var bridge = new BaBaBooeyStrap.App.Bridge.UiBridgeDispatcher(vm, settingsMgr, stateMgr, paths);

            await bridge.HandleMessageAsync("""{"id":"1","method":"settings.patch","params":{"complianceAcknowledged":true,"hudEnabled":true,"hudCorner":"BottomLeft","hudOpacity":0.65,"hudHotkey":"Ctrl+Alt+H","commandBarHotkey":"Ctrl+Alt+K"}}""");
            settings.Companion.ComplianceAcknowledged.Should().BeTrue();
            settings.Companion.HudEnabled.Should().BeTrue();
            settings.Companion.HudCorner.Should().Be(HudCorner.BottomLeft);
            settings.Companion.HudOpacity.Should().Be(0.65);

            // Timers lifecycle via RPC: start -> pause -> resume -> remove
            string startRes = await bridge.HandleMessageAsync("""{"id":"t1","method":"companion.timers.startStopwatch","params":{"label":"Quest Timer"}}""");
            startRes.Should().Contain("Quest Timer");
            vm.Companion.Timers.Should().ContainSingle();
            string timerId = vm.Companion.Timers[0].TimerId;

            await bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new { id = "t2", method = "companion.timers.togglePause", @params = new { timerId } }));
            vm.Companion.Timers[0].IsRunning.Should().BeFalse();

            await bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new { id = "t3", method = "companion.timers.togglePause", @params = new { timerId } }));
            vm.Companion.Timers[0].IsRunning.Should().BeTrue();

            vm.Companion.ResetTimer(timerId);
            vm.Companion.Timers[0].Remaining.Should().Be(TimeSpan.Zero);

            await bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new { id = "t4", method = "companion.timers.remove", @params = new { timerId } }));
            vm.Companion.Timers.Should().BeEmpty();

            vm.Companion.StartStopwatch("Quest Timer");
            vm.Companion.Timers.Should().ContainSingle();

            await bridge.HandleMessageAsync("""{"id":"n1","method":"companion.notes.save","params":{"placeId":1818,"note":"Bring sword"}}""");
            vm.Companion.GetPlaceNote(1818).Should().Be("Bring sword");

            var browserPage = await vm.Companion.BrowsePublicServersAsync(1818);
            browserPage.Servers.Should().ContainSingle(s => s.Id == "srv-1");
            var hop = await vm.Companion.FindLowestPingServerAsync(1818);
            hop.Should().NotBeNull();
            hop!.ServerId.Should().Be("srv-1");
            (await vm.Companion.ProbeEndpointRttAsync("1.1.1.1")).Should().Be(22);
            await vm.Companion.RefreshHistoryAsync();
            vm.Companion.RecentSessions.Should().ContainSingle(s => s.SessionId == "s1");

            // Hop result contains selected server ID
            hop.ServerId.Should().Be("srv-1");
        });
    }

    [Fact]
    public void CompanionHudOverlayWindow_AppliesAllThreeSkinsCleanlyOnStaThread()
    {
        StaWpfRunner.Run(() =>
        {
            using var vm = CreateAuditedViewModel(_tempDir);
            var hud = new CompanionHudOverlayWindow { Left = -8000, Top = -8000 };
            AttachSharedResources(hud, LocalizationService.EnglishTag);
            try
            {
                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    hud.ApplySkinVisuals(skin, ThemePalette.ObsidianIndigo, isLight: false, AnimationIntensity.Showcase);
                    hud.ActiveSkin.Should().Be(skin);
                    hud.Measure(new Size(460, 320));
                    hud.Arrange(new Rect(0, 0, 460, 320));
                    hud.UpdateLayout();
                    var audit = WpfLayoutAuditor.Audit(hud, 460, 320, 1.0);
                    audit.IsValid.Should().BeTrue($"CompanionHudOverlayWindow.{skin} must pass layout audit");
                }
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    public void CompanionHudOverlayWindow_ClickThroughCornerDockingMoveTrackingAndAutoHide()
    {
        StaWpfRunner.Run(() =>
        {
            var targetWindow = new Window
            {
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Left = 180,
                Top = 140,
                Width = 640,
                Height = 480,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);

            try
            {
                targetWindow.Show();
                StaWpfRunner.PumpDispatcher();
                nint targetHwnd = new WindowInteropHelper(targetWindow).Handle;
                targetHwnd.Should().NotBe(nint.Zero);

                var settings = new CompanionSettings
                {
                    ComplianceAcknowledged = true,
                    HudEnabled = true,
                    HudOpacity = 0.72,
                    HudCorner = HudCorner.TopLeft
                };

                var snapshot = new CompanionHudSnapshot(
                    1818,
                    "Classic Crossroads",
                    "job-1",
                    "Tokyo · AP-East",
                    35,
                    TimeSpan.FromMinutes(10),
                    TimeSpan.FromMinutes(3),
                    "Slot #1",
                    IsAutoMuted: true,
                    IsEcoQoS: true,
                    Timers:
                    [
                        new SessionTimerEntry("1", "Timer 1", true, TimeSpan.Zero, TimeSpan.FromSeconds(10), true),
                        new SessionTimerEntry("2", "Timer 2", true, TimeSpan.Zero, TimeSpan.FromSeconds(20), true),
                        new SessionTimerEntry("3", "Timer 3", true, TimeSpan.Zero, TimeSpan.FromSeconds(30), true),
                        new SessionTimerEntry("4", "Timer 4", true, TimeSpan.Zero, TimeSpan.FromSeconds(40), true)
                    ]);

                // 1. Show & verify click-through extended window style flags
                hud.Refresh(targetHwnd, settings, snapshot);
                hud.IsVisible.Should().BeTrue();
                hud.Opacity.Should().BeApproximately(0.72, 0.001);
                hud.DisplayedLines.Should().Contain(l => l.Contains("Classic Crossroads", StringComparison.Ordinal));
                hud.DisplayedLines.Should().Contain(l => l.Contains("35 ms", StringComparison.Ordinal));
                hud.DisplayedLines.Should().NotContain(l => l.Contains("Timer 4", StringComparison.Ordinal));

                nint hudHwnd = new WindowInteropHelper(hud).Handle;
                long exStyle = User32.GetWindowLongPtr(hudHwnd, User32.GWL_EXSTYLE).ToInt64();
                (exStyle & User32.WS_EX_TRANSPARENT).Should().Be(User32.WS_EX_TRANSPARENT);
                (exStyle & User32.WS_EX_NOACTIVATE).Should().Be(User32.WS_EX_NOACTIVATE);
                (exStyle & User32.WS_EX_TOOLWINDOW).Should().Be(User32.WS_EX_TOOLWINDOW);

                // 2. Verify all 4 corner docking calculations and live Refresh docking
                var targetRect = new User32.RECT { Left = 100, Top = 100, Right = 900, Bottom = 700 };
                var tl = CompanionHudOverlayWindow.ComputeDockedBounds(targetRect, HudCorner.TopLeft, 200, 80);
                var tr = CompanionHudOverlayWindow.ComputeDockedBounds(targetRect, HudCorner.TopRight, 200, 80);
                var bl = CompanionHudOverlayWindow.ComputeDockedBounds(targetRect, HudCorner.BottomLeft, 200, 80);
                var br = CompanionHudOverlayWindow.ComputeDockedBounds(targetRect, HudCorner.BottomRight, 200, 80);

                tl.Left.Should().Be(112);
                tl.Top.Should().Be(112);
                tr.Left.Should().Be(900 - 200 - 12);
                tr.Top.Should().Be(112);
                bl.Left.Should().Be(112);
                bl.Top.Should().Be(700 - 80 - 12);
                br.Left.Should().Be(900 - 200 - 12);
                br.Top.Should().Be(700 - 80 - 12);

                settings.HudCorner = HudCorner.BottomRight;
                hud.Refresh(targetHwnd, settings, snapshot);
                int beforeMoveX = hud.LastDockedX;
                int beforeMoveY = hud.LastDockedY;

                // 3. Target window move tracking
                targetWindow.Left = 320;
                targetWindow.Top = 260;
                StaWpfRunner.PumpDispatcher();
                hud.Refresh(targetHwnd, settings, snapshot);
                hud.LastDockedX.Should().BeGreaterThan(beforeMoveX);
                hud.LastDockedY.Should().BeGreaterThan(beforeMoveY);

                // 4. Opacity clamping bounds
                settings.HudOpacity = 0.01;
                hud.Refresh(targetHwnd, settings, snapshot);
                hud.Opacity.Should().BeApproximately(0.15, 0.001);

                // 5. Auto-hide when HudEnabled=false, ComplianceAcknowledged=false, or target=0
                settings.HudEnabled = false;
                hud.Refresh(targetHwnd, settings, snapshot);
                hud.IsVisible.Should().BeFalse();

                settings.HudEnabled = true;
                settings.ComplianceAcknowledged = false;
                hud.Refresh(targetHwnd, settings, snapshot);
                hud.IsVisible.Should().BeFalse();

                settings.ComplianceAcknowledged = true;
                hud.Refresh(nint.Zero, settings, snapshot);
                hud.IsVisible.Should().BeFalse();
            }
            finally
            {
                hud.ForceClose();
                targetWindow.Close();
            }
        });
    }

    [Fact]
    public void CommandBarOverlayWindow_ExecutesQuickActionsAndRestoresFocusOnCloseAndEsc()
    {
        StaWpfRunner.Run(() =>
        {
            var invoked = new List<string>();
            nint restoredHwnd = nint.Zero;
            var fakeTargetHwnd = new nint(0x123456);

            CommandBarActionCallbacks CreateCallbacks() => new()
            {
                QuickSwitcher = () => invoked.Add("QuickSwitcher"),
                NextWindow = () => invoked.Add("NextWindow"),
                TileGrid = () => invoked.Add("TileGrid"),
                ToggleMute = h => invoked.Add($"ToggleMute:{h}"),
                ToggleBorderless = h => invoked.Add($"ToggleBorderless:{h}"),
                ToggleEcoQoS = h => invoked.Add($"ToggleEcoQoS:{h}"),
                StartStopwatch = () => invoked.Add("StartStopwatch"),
                ToggleHud = () => invoked.Add("ToggleHud"),
                RestoreFocus = h =>
                {
                    restoredHwnd = h;
                    return true;
                }
            };

            void ClickAction(string buttonName, bool expectsFocusRestore)
            {
                restoredHwnd = nint.Zero;
                var win = new CommandBarOverlayWindow(CreateCallbacks(), fakeTargetHwnd)
                {
                    Left = -8000,
                    Top = -8000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                AttachSharedResources(win, LocalizationService.EnglishTag);
                try
                {
                    win.Show();
                    StaWpfRunner.PumpDispatcher();
                    var btn = (System.Windows.Controls.Button)win.FindName(buttonName);
                    btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    if (expectsFocusRestore)
                        restoredHwnd.Should().Be(fakeTargetHwnd);
                    else
                        restoredHwnd.Should().Be(nint.Zero);
                }
                finally
                {
                    if (win.IsVisible) win.Close();
                }
            }

            ClickAction("QuickSwitcherButton", expectsFocusRestore: false);
            ClickAction("NextWindowButton", expectsFocusRestore: false);
            ClickAction("TileGridButton", expectsFocusRestore: true);
            ClickAction("ToggleMuteButton", expectsFocusRestore: true);
            ClickAction("ToggleBorderlessButton", expectsFocusRestore: true);
            ClickAction("ToggleEcoQoSButton", expectsFocusRestore: true);
            ClickAction("StartStopwatchButton", expectsFocusRestore: true);
            ClickAction("ToggleHudButton", expectsFocusRestore: true);

            invoked.Should().Contain([
                "QuickSwitcher",
                "NextWindow",
                "TileGrid",
                $"ToggleMute:{fakeTargetHwnd}",
                $"ToggleBorderless:{fakeTargetHwnd}",
                $"ToggleEcoQoS:{fakeTargetHwnd}",
                "StartStopwatch",
                "ToggleHud"
            ]);

            // CloseWithFocusRestore (Esc / Close button path) restores focus cleanly
            restoredHwnd = nint.Zero;
            var escWin = new CommandBarOverlayWindow(CreateCallbacks(), fakeTargetHwnd)
            {
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            AttachSharedResources(escWin, LocalizationService.EnglishTag);
            escWin.Show();
            StaWpfRunner.PumpDispatcher();
            escWin.CloseWithFocusRestore();
            escWin.IsVisible.Should().BeFalse();
            restoredHwnd.Should().Be(fakeTargetHwnd);
        });
    }

    [Fact]
    public void CliFlagMatrix_ParsesSupportedFlagsPrunesBloxshadeAndRoutesStartupActions()
    {
        var menu = new LaunchSettings(["-menu"]);
        menu.MenuFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(menu).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.ShowMenu);

        var quietNoLaunch = new LaunchSettings(["-quiet", "-nolaunch"]);
        quietNoLaunch.QuietFlag.Active.Should().BeTrue();
        quietNoLaunch.NoLaunchFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(quietNoLaunch).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);

        var testQuiet = new LaunchSettings(["-testmode", "-quiet", "-nogpu"]);
        testQuiet.TestModeFlag.Active.Should().BeTrue();
        testQuiet.QuietFlag.Active.Should().BeTrue();
        testQuiet.NoGPUFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(testQuiet).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);

        var accountPlace = new LaunchSettings(["-account", "Alice", "-placeid", "1818", "-upgrade"]);
        accountPlace.AccountFlag.Active.Should().BeTrue();
        accountPlace.AccountFlag.Data.Should().Be("Alice");
        accountPlace.TargetFlag.Active.Should().BeTrue();
        accountPlace.TargetFlag.Data.Should().Be("1818");
        accountPlace.UpgradeFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(accountPlace).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.LaunchAccount);

        var holdMenu = new LaunchSettings(["-hold", "-menu"]);
        holdMenu.HoldFlag.Active.Should().BeTrue();
        holdMenu.MenuFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(holdMenu).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.EnableHold);

        var noHoldDeepLink = new LaunchSettings(["-nohold", "roblox://experiences/start?placeId=1818"]);
        noHoldDeepLink.NoHoldFlag.Active.Should().BeTrue();
        noHoldDeepLink.RobloxLaunchMode.Should().Be(LaunchMode.Player);
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(noHoldDeepLink).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.LaunchPlayer);

        var bgUpdater = new LaunchSettings(["-backgroundupdater"]);
        bgUpdater.BackgroundUpdaterFlag.Active.Should().BeTrue();
        global::BaBaBooeyStrap.App.App.ResolveCliStartupAction(bgUpdater).Should().Be(global::BaBaBooeyStrap.App.App.CliStartupAction.RunBackgroundUpdaterAndExit);

        // Verify -bloxshade is pruned and has no LaunchFlag on LaunchSettings
        var bloxshadeParsed = new LaunchSettings(["-bloxshade", "-quiet"]);
        bloxshadeParsed.QuietFlag.Active.Should().BeTrue();
        typeof(LaunchSettings).GetProperties().Should().NotContain(p => p.Name.Contains("Bloxshade", StringComparison.OrdinalIgnoreCase));
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private sealed class StubPingProbe(int rttMs) : IPingProbe
    {
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<int?>(rttMs);
    }
}
