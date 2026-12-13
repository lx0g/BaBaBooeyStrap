using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BaBaBooeyStrap.Tests.Tier4_RealWorldScenarios;

[Trait("Tier", "Tier4")]
[Trait("Requirement", "R2")]
[Trait("Feature", "F15")]
[Trait("Feature", "F16")]
[Trait("Feature", "F17")]
[Trait("Feature", "F18")]
[Trait("Category", "R4Companion")]
[Collection("LocalizationSingleton")]
public sealed class Scenario9_R2UiWorkspaceRoundTripAndOverlayCliTests : IDisposable
{
    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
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

    private static void AssertMainWindowLayoutClean(MainWindow window, string languageTag, double width, double height, double dpiScale)
    {
        bool isLight = ThemeService.ResolveApplicationTheme(window.ViewModel.WindowIntegrations.CurrentThemeMode) == ApplicationTheme.Light;
        byte tint = window.ViewModel.WindowIntegrations.UseAcrylicBackground
            ? window.ViewModel.WindowIntegrations.AcrylicBackgroundOpacity
            : byte.MaxValue;

        var rootContent = (FrameworkElement)window.Content;
        rootContent.DataContext = window.ViewModel;
        window.Content = null;
        try
        {
            AttachSharedResources(rootContent, languageTag, isLight ? ApplicationTheme.Light : ApplicationTheme.Dark);
            ThemeService.ApplyWorkspacePalette(rootContent.Resources, window.ViewModel.WindowIntegrations.CurrentPalette, isLight, tint);
            WpfLayoutAuditor.AssertLayoutClean(rootContent, width, height, dpiScale);
        }
        finally
        {
            rootContent.LayoutTransform = System.Windows.Media.Transform.Identity;
            window.Content = rootContent;
        }
    }

    [Fact]
    public async Task Scenario9_R2MainWindowWorkspaceAndStudioRoundTrip_PersistsV2SettingsAndAuditsCleanly()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new SettingsStore(sandbox.SettingsFile);
            settingsMgr.Load();
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
            var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
            accountStore.Upsert(new RobloxAccount
            {
                Id = Guid.NewGuid(),
                Username = "Scenario9Player",
                DisplayName = "Scenario 9 Player",
                UserId = 9009,
                Cookie = "cookie_9009",
                IsPrimary = true
            });
            var targetStore = new JoinTargetStore(sandbox.TargetsFile);
            targetStore.Upsert(new SavedJoinTarget
            {
                Id = Guid.NewGuid(),
                Name = "Crossroads",
                TargetInput = "1818",
                PlaceId = 1818
            });

            using var vm = new MainWindowViewModel(
                settingsMgr.Prop,
                accountStore: accountStore,
                paths: sandbox,
                stateManager: stateMgr,
                robloxStateManager: robloxStateMgr,
                joinTargetStore: targetStore,
                settingsManager: settingsMgr,
                loadSynchronously: false);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
            {
                Width = 1200 / 1.25,
                Height = 780 / 1.25,
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            AttachSharedResources(window, LocalizationService.EnglishTag);

            try
            {
                window.Show();
                await vm.InitializeAsync();
                StaWpfRunner.PumpDispatcher();

                // Configure R2 theme, palette, UI skin, acrylic & reduced motion
                vm.WindowIntegrations.CurrentPalette = ThemePalette.SakuraInk;
                vm.WindowIntegrations.CurrentThemeMode = ThemeMode.Dark;
                vm.WindowIntegrations.CurrentUiStyle = UiStyle.LiquidSpatial;
                vm.WindowIntegrations.UseAcrylicBackground = true;
                vm.WindowIntegrations.AcrylicBackgroundOpacity = 190;
                vm.WindowIntegrations.ReducedMotion = true;

                // Configure Studio profile, sound pack & FastFlag snapshot
                vm.Studio.SelectedSoundPack = SoundPackPreset.OldJump;
                vm.Studio.SaveExperienceProfile(new ExperienceProfile
                {
                    Id = "s9-profile",
                    Name = "Scenario 9 Ranked",
                    PlaceId = 1818,
                    PreferredSoundPack = SoundPackPreset.OldJump,
                    CompanionHudEnabled = true
                }, out string? err).Should().BeTrue(err);
                vm.FastFlags.FastFlagManager.SetFlag("FFlagDebugDisplayFPS", true);
                var snapshot = await vm.Studio.CreateSnapshotAsync("S9Baseline");
                snapshot.Label.Should().Be("S9Baseline");

                // Switch all 3 UI skins & audit MainWindow host shell at (1200, 780) @ 1.25x and (720, 520) @ 1.5x
                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    string patchRes = await window.Bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        id = $"s9-{skin}",
                        method = "settings.patch",
                        @params = new { uiStyle = skin.ToString() }
                    }));
                    patchRes.Should().Contain("\"ok\":true");
                    StaWpfRunner.PumpDispatcher(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    AssertMainWindowLayoutClean(window, LocalizationService.EnglishTag, 1200, 780, 1.25);
                }

                // Restore LiquidSpatial before saving v2 bundle
                vm.WindowIntegrations.CurrentUiStyle = UiStyle.LiquidSpatial;

                window.Width = 720 / 1.5;
                window.Height = 520 / 1.5;
                StaWpfRunner.PumpDispatcher();
                AssertMainWindowLayoutClean(window, LocalizationService.EnglishTag, 720, 520, 1.5);

                // Save v2 settings & export profile bundle
                vm.SaveSettings(settingsMgr);
                string bundlePath = Path.Combine(sandbox.Temp, "scenario9_bundle.json");
                vm.ExportProfileToFile(bundlePath);
                File.Exists(bundlePath).Should().BeTrue();
            }
            finally
            {
                window.ForceClose();
            }

            // Reload from disk and verify exact v2 round-trip
            var reloaded = new SettingsStore(sandbox.SettingsFile);
            reloaded.Load();
            reloaded.Prop.SettingsVersion.Should().Be(2);
            reloaded.Prop.UiStyle.Should().Be(UiStyle.LiquidSpatial);
            reloaded.Prop.AnimationIntensity.Should().Be(AnimationIntensity.Reduced);
            reloaded.Prop.ThemePalette.Should().Be(ThemePalette.SakuraInk);
            reloaded.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
            reloaded.Prop.UseAcrylicBackground.Should().BeTrue();
            reloaded.Prop.AcrylicBackgroundOpacity.Should().Be(190);
            reloaded.Prop.ReducedMotion.Should().BeTrue();
            reloaded.Prop.SelectedSoundPack.Should().Be(SoundPackPreset.OldJump);
            reloaded.Prop.ExperienceProfiles.Should().ContainSingle(p => p.Id == "s9-profile");
        });
    }

    [Fact]
    public async Task Scenario9_R4CompanionOverlaysAndCliDispatch_IntegratesWithNativeWindowAndTelemetry()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var targetWin = new E2eNativeTestWindow("Roblox", 140, 120, 820, 620, visible: true);

            var tracker = new RunningInstanceTracker(
                () => new Settings(),
                new Win32WindowInterop(),
                new StubMonitorProvider(),
                windowProbe: () => [new ObservedRobloxWindow(Environment.ProcessId, targetWin.Hwnd, "Roblox", false, true, StubMonitorProvider.DefaultMonitor)]);
            tracker.RefreshNow();
            var history = new SessionHistoryStore(Path.Combine(sandbox.Base, "SessionHistory.json"));
            await history.RecordSessionStartAsync(new SessionHistoryEntry
            {
                SessionId = "s9-sess",
                PlaceId = 1818,
                GameName = "Crossroads",
                ServerRegion = "Tokyo · AP-East",
                EstimatedPingMs = 24,
                StartedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-15),
                ProcessId = Environment.ProcessId
            });

            var timers = new SessionTimerService(notesDirectory: Path.Combine(sandbox.Base, "PlaceNotes"));
            var companionSettings = new CompanionSettings
            {
                ComplianceAcknowledged = true,
                HudEnabled = true,
                HudCorner = HudCorner.TopRight,
                HudOpacity = 0.85
            };

            await using var hudService = new CompanionHudStateService(
                tracker,
                history,
                timers,
                new WasapiAudioController(new EmptyAudioProvider()),
                new ProcessErgonomicsService(new StubErgonomicsInterop()),
                () => companionSettings);

            var hudWindow = new CompanionHudOverlayWindow();
            AttachSharedResources(hudWindow, LocalizationService.EnglishTag);

            try
            {
                await hudService.RefreshOnceAsync();
                hudWindow.Refresh(targetWin.Hwnd, companionSettings, hudService.CurrentSnapshot);
                hudWindow.IsVisible.Should().BeTrue();
                hudWindow.DisplayedLines.Should().Contain(l => l.Contains("Crossroads", StringComparison.Ordinal));

                nint hudHwnd = new WindowInteropHelper(hudWindow).Handle;
                long exStyle = User32.GetWindowLongPtr(hudHwnd, User32.GWL_EXSTYLE).ToInt64();
                (exStyle & User32.WS_EX_TRANSPARENT).Should().Be(User32.WS_EX_TRANSPARENT);

                // Relocate target window -> HUD tracks movement
                int oldX = hudWindow.LastDockedX;
                User32.SetWindowPos(targetWin.Hwnd, nint.Zero, 360, 220, 820, 620, 0x0014);
                hudWindow.Refresh(targetWin.Hwnd, companionSettings, hudService.CurrentSnapshot);
                hudWindow.LastDockedX.Should().BeGreaterThan(oldX);

                // CommandBarOverlayWindow executes stopwatch & restores focus to targetWin
                nint restored = nint.Zero;
                var cmdBar = new CommandBarOverlayWindow(
                    new CommandBarActionCallbacks
                    {
                        StartStopwatch = () => timers.StartStopwatch("S9 Timer"),
                        RestoreFocus = h =>
                        {
                            restored = h;
                            return true;
                        }
                    },
                    targetWin.Hwnd)
                {
                    Left = -8000,
                    Top = -8000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                AttachSharedResources(cmdBar, LocalizationService.EnglishTag);
                cmdBar.Show();
                StaWpfRunner.PumpDispatcher();
                ((Button)cmdBar.FindName("StartStopwatchButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                restored.Should().Be(targetWin.Hwnd);
                timers.GetTimers().Should().ContainSingle(t => t.Label == "S9 Timer");

                // CLI routing verification
                var cli = new LaunchSettings(["-account", "Scenario9Player", "-placeid", "1818", "-nohold", "-testmode", "-nogpu"]);
                BaBaBooeyStrap.App.App.ResolveCliStartupAction(cli)
                    .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.LaunchAccount);
            }
            finally
            {
                hudWindow.ForceClose();
                await tracker.DisposeAsync();
            }
        });
    }

    private sealed class EmptyAudioProvider : IAudioSessionProvider
    {
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default) => [];
    }

    private sealed class StubErgonomicsInterop : IProcessErgonomicsInterop
    {
        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            win32Error = 0;
            return true;
        }
    }

    private sealed class StubMonitorProvider : IMonitorProvider
    {
        public static readonly MonitorInfo DefaultMonitor = new(
            1, @"\\.\DISPLAY1", true,
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });
        public IReadOnlyList<MonitorInfo> GetMonitors() => [DefaultMonitor];
        public MonitorInfo GetPrimaryMonitor() => DefaultMonitor;
        public MonitorInfo GetMonitorFromCursor() => DefaultMonitor;
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => DefaultMonitor;
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => DefaultMonitor;
    }
}
