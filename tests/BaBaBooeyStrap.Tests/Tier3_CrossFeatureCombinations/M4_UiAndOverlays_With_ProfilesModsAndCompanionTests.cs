using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Collection("LocalizationSingleton")]
public sealed class M4_UiAndOverlays_With_ProfilesModsAndCompanionTests : IDisposable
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

    [Fact]
    public async Task T3_MainWindowAndStudio_With_ExperienceProfileModPacksAndFastFlagSnapshot_AppliesAndPersists()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            string packDir = Path.Combine(sandbox.Base, "ModPacks", "hud-clean");
            Directory.CreateDirectory(Path.Combine(packDir, "content", "textures"));
            File.WriteAllText(Path.Combine(packDir, "pack.json"), """{"id":"hud-clean","name":"HUD Clean","version":"2.0.0","author":"QA"}""");
            File.WriteAllText(Path.Combine(packDir, "content", "textures", "hud.png"), "png");

            var settingsMgr = new SettingsStore(sandbox.SettingsFile);
            settingsMgr.Load();
            using var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, settingsManager: settingsMgr, loadSynchronously: false);
            await vm.InitializeAsync();

            var profile = new ExperienceProfile
            {
                Id = "prof-t3",
                Name = "Competitive",
                PlaceId = 1818,
                PreferredSoundPack = SoundPackPreset.OldJump,
                EnabledModPackIds = ["hud-clean"],
                FastFlagOverrides = new Dictionary<string, object> { ["DFIntTaskSchedulerTargetFps"] = 240 }
            };
            vm.Studio.SaveExperienceProfile(profile, out _).Should().BeTrue();
            vm.Studio.SelectedSoundPack = SoundPackPreset.OldJump;
            await vm.Studio.SetModPackEnabledAsync(vm.Studio.ModPacks.Single(p => p.Id == "hud-clean"), true);
            var snapshot = await vm.Studio.CreateSnapshotAsync("BeforeLaunch");
            vm.SaveSettings(settingsMgr);

            var reloaded = new SettingsStore(sandbox.SettingsFile);
            reloaded.Load();
            reloaded.Prop.SelectedSoundPack.Should().Be(SoundPackPreset.OldJump);
            reloaded.Prop.ExperienceProfiles.Should().ContainSingle(p => p.Id == "prof-t3");
            reloaded.Prop.ModPacks.Should().ContainSingle(m => m.Id == "hud-clean" && m.Enabled);
            snapshot.Label.Should().Be("BeforeLaunch");
        });
    }

    [Fact]
    public async Task T3_MainWindowAndAccounts_With_DpapiStoreJoinTargetAndMultiInstance_SyncsWorkspace()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var helper = new ParameterizedMutexTestHelper("T3_M4_Acc");
            using var controller = new WindowsMultiInstanceController(helper.MutexName, helper.EventName);
            controller.Enable();

            var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
            accountStore.Upsert(new RobloxAccount { Id = Guid.NewGuid(), Username = "WorkspaceAcc", UserId = 777, Cookie = "c777", IsPrimary = true });

            var targetStore = new JoinTargetStore(sandbox.TargetsFile);
            targetStore.Upsert(new SavedJoinTarget { Id = Guid.NewGuid(), Name = "Lobby", TargetInput = "1818", PlaceId = 1818 });

            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            var stateMgr = new JsonManager<State>(sandbox.StateFile);

            using var vm = new MainWindowViewModel(
                settingsMgr.Prop,
                accountStore: accountStore,
                multiInstanceController: controller,
                paths: sandbox,
                stateManager: stateMgr,
                joinTargetStore: targetStore,
                settingsManager: settingsMgr,
                loadSynchronously: false);

            await vm.InitializeAsync();
            vm.AccountManagement.Accounts.Should().ContainSingle(a => a.Username == "WorkspaceAcc");
            vm.AccountManagement.SavedTargets.Should().ContainSingle(t => t.PlaceId == 1818);
            vm.AccountManagement.OwnsMutex.Should().BeTrue();
        });
    }

    [Fact]
    public async Task T3_CompanionOverlays_With_CompanionHudStateAndSessionTimers_DrivesLiveHudAndCommandBar()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var targetWin = new E2eNativeTestWindow("Roblox", 100, 100, 800, 600, visible: true);

            var tracker = new RunningInstanceTracker(
                () => new Settings(),
                new Win32WindowInterop(),
                new StubMonitorProvider(),
                windowProbe: () => [new ObservedRobloxWindow(Environment.ProcessId, targetWin.Hwnd, "Roblox", false, true, StubMonitorProvider.DefaultMonitor)]);
            tracker.RefreshNow();
            await using var hudSvc = new CompanionHudStateService(
                tracker,
                new SessionHistoryStore(Path.Combine(sandbox.Base, "SessionHistory.json")),
                new SessionTimerService(notesDirectory: Path.Combine(sandbox.Base, "PlaceNotes")),
                new WasapiAudioController(new EmptyAudioProvider()),
                new ProcessErgonomicsService(new StubErgonomicsInterop()),
                () => new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true, HudCorner = HudCorner.TopLeft });

            var hudWindow = new BaBaBooeyStrap.App.Views.Dialogs.CompanionHudOverlayWindow();
            AttachSharedResources(hudWindow, LocalizationService.EnglishTag);
            try
            {
                await hudSvc.RefreshOnceAsync();
                hudWindow.Refresh(
                    targetWin.Hwnd,
                    new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true, HudCorner = HudCorner.TopLeft },
                    hudSvc.CurrentSnapshot);
                hudWindow.IsVisible.Should().BeTrue();

                bool hudToggled = false;
                var cmdBar = new BaBaBooeyStrap.App.Views.Dialogs.CommandBarOverlayWindow(
                    new BaBaBooeyStrap.App.Views.Dialogs.CommandBarActionCallbacks
                    {
                        ToggleHud = () => hudToggled = true,
                        RestoreFocus = _ => true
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
                ((Button)cmdBar.FindName("ToggleHudButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                hudToggled.Should().BeTrue();
            }
            finally
            {
                hudWindow.ForceClose();
                await tracker.DisposeAsync();
            }
        });
    }

    [Fact]
    public void T3_CliDispatchAndLocalization_With_SettingsV2AndThemePalette_ResolvesLaunchAndLocalePreview()
    {
        using var sandbox = new TestSandboxPaths();
        LocalizationService.Instance.ApplyLanguage(AppLanguage.TraditionalChinese);
        var settings = new Settings
        {
            Language = AppLanguage.TraditionalChinese,
            ThemePalette = ThemePalette.SakuraInk,
            Locale = "zh-tw",
            ForceRobloxLanguage = true
        };
        using var vm = new MainWindowViewModel(settings, paths: sandbox);

        vm.WindowIntegrations.CurrentPalette.Should().Be(ThemePalette.SakuraInk);
        vm.LaunchSettings.EffectiveRobloxLocalePreview.Should().Contain("zh");

        var cli = new LaunchSettings(["-account", "MainUser", "-placeid", "1818", "-nohold"]);
        cli.NoHoldFlag.Active.Should().BeTrue();
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(cli)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.LaunchAccount);
    }

    [Fact]
    public void T3_ExportImportProfileBundle_With_MainWindowViewModelAndFastFlags_RoundTripsUiAndStudioState()
    {
        using var sandbox = new TestSandboxPaths();
        var mgr = new SettingsStore(sandbox.SettingsFile);
        mgr.Load();
        string bundlePath = Path.Combine(sandbox.Temp, "exported_m4_bundle.json");

        using (var sourceVm = new MainWindowViewModel(mgr.Prop, paths: sandbox, settingsManager: mgr))
        {
            sourceVm.WindowIntegrations.CurrentPalette = ThemePalette.ArcticSlate;
            sourceVm.WindowIntegrations.ReducedMotion = true;
            sourceVm.FastFlags.FastFlagManager.SetFlag("FFlagDebugDisplayFPS", true);
            sourceVm.ExportProfileToFile(bundlePath);
        }

        using var sandbox2 = new TestSandboxPaths();
        var mgr2 = new SettingsStore(sandbox2.SettingsFile);
        mgr2.Load();
        using var targetVm = new MainWindowViewModel(mgr2.Prop, paths: sandbox2, settingsManager: mgr2);
        targetVm.ImportProfileFromFile(bundlePath, mgr2);

        targetVm.WindowIntegrations.CurrentPalette.Should().Be(ThemePalette.ArcticSlate);
        targetVm.WindowIntegrations.ReducedMotion.Should().BeTrue();
        targetVm.FastFlags.FastFlagManager.Flags.Should().ContainKey("FFlagDebugDisplayFPS");
    }

    [Fact]
    public void T3_PublishSecurityAndAppResources_With_XmlThemeAndSoundPacks_MaintainsIntegrityBoundary()
    {
        using var sandbox = new TestSandboxPaths();
        string soundDest = Path.Combine(sandbox.Modifications);
        SoundPackResources.Materialize(SoundPackPreset.OldJump, soundDest);
        File.Exists(Path.Combine(soundDest, "content", "sounds", "action_jump.mp3")).Should().BeTrue();

        var parsed = XmlThemeParser.Parse("<Theme Name=\"T3Dark\"><Colors Background=\"#FF121820\" Foreground=\"#FFF0F6FC\"/></Theme>");
        parsed.Name.Should().Be("T3Dark");
        parsed.Background.Should().Be("#FF121820");

        string repoRoot = BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.StaticSecurityBoundaryScanner.FindRepositoryRoot();
        string appDir = Path.Combine(repoRoot, "src", "BaBaBooeyStrap.App");
        foreach (string file in Directory.EnumerateFiles(appDir, "*.cs", SearchOption.AllDirectories))
        {
            string src = File.ReadAllText(file);
            BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.StaticSecurityBoundaryScanner.ScanMemoryReadWrite(file, src).Should().BeEmpty();
            BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.StaticSecurityBoundaryScanner.ScanRemoteInjection(file, src).Should().BeEmpty();
        }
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
            new BaBaBooeyStrap.Core.Interop.User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new BaBaBooeyStrap.Core.Interop.User32.RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 });
        public IReadOnlyList<MonitorInfo> GetMonitors() => [DefaultMonitor];
        public MonitorInfo GetPrimaryMonitor() => DefaultMonitor;
        public MonitorInfo GetMonitorFromCursor() => DefaultMonitor;
        public MonitorInfo GetMonitorFromWindow(nint hWnd) => DefaultMonitor;
        public MonitorInfo? FindMonitorByDeviceName(string? deviceName) => DefaultMonitor;
    }
}
