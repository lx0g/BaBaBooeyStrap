using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Windows;
using BaBaBooeyStrap.App.DependencyInjection;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.ViewModels.Accounts;
using BaBaBooeyStrap.App.ViewModels.Sections;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Mods;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Profiles;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.MultiInstance.Abstractions;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using Wpf.Ui.Appearance;

namespace BaBaBooeyStrap.Tests.App;

[Collection("GlobalPathsIsolation")]
public sealed class M4_FoundationAndViewModelTests : IDisposable
{
    private readonly string _tempDir;

    public M4_FoundationAndViewModelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"BBBS_M41_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch { }
    }

    [Theory]
    [InlineData("-placeid", "1818")]
    [InlineData("-place-id", "2753915549")]
    [InlineData("-target", "920587237")]
    public void LaunchSettings_TargetFlag_ParsesPlaceIdAndTargetAliases(string flag, string value)
    {
        var parsed = new LaunchSettings([flag, value]);

        parsed.TargetFlag.Active.Should().BeTrue();
        parsed.TargetFlag.Data.Should().Be(value);
    }

    [Theory]
    [InlineData("-placeid=1818", "1818")]
    [InlineData("-place-id=2753915549", "2753915549")]
    [InlineData("--placeid=920587237", "920587237")]
    [InlineData("-target=1818", "1818")]
    [InlineData("--Place-Id=445566", "445566")]
    [InlineData("-target=https://www.roblox.com/games/1818/Classic?ref=abc", "https://www.roblox.com/games/1818/Classic?ref=abc")]
    public void LaunchSettings_TargetFlag_ParsesEqualsKeyValueSyntax(string token, string expectedData)
    {
        var parsed = new LaunchSettings([token, "-quiet"]);

        parsed.TargetFlag.Active.Should().BeTrue();
        parsed.TargetFlag.Data.Should().Be(expectedData);
        parsed.QuietFlag.Active.Should().BeTrue();
    }

    [Fact]
    public void LaunchSettings_ValueFlag_WithEmptyEqualsValue_DoesNotConsumeFollowingFlag()
    {
        var parsed = new LaunchSettings(["-placeid=", "-menu"]);

        parsed.TargetFlag.Active.Should().BeTrue();
        parsed.TargetFlag.Data.Should().BeNull();
        parsed.MenuFlag.Active.Should().BeTrue();
    }

    [Fact]
    public void LaunchSettings_TargetFlag_MissingValueFollowedByFlag_DoesNotSwallowFollowingFlag()
    {
        var menuCase = new LaunchSettings(["-placeid", "-menu"]);
        menuCase.TargetFlag.Active.Should().BeTrue();
        menuCase.TargetFlag.Data.Should().BeNull();
        menuCase.MenuFlag.Active.Should().BeTrue();

        var quietCase = new LaunchSettings(["-place-id", "-quiet"]);
        quietCase.TargetFlag.Active.Should().BeTrue();
        quietCase.TargetFlag.Data.Should().BeNull();
        quietCase.QuietFlag.Active.Should().BeTrue();

        var testModeCase = new LaunchSettings(["-target", "-testmode"]);
        testModeCase.TargetFlag.Active.Should().BeTrue();
        testModeCase.TargetFlag.Data.Should().BeNull();
        testModeCase.TestModeFlag.Active.Should().BeTrue();
    }

    [Fact]
    public async Task RobloxAuthService_GetGameInfoByPlaceIdAsync_PreservesGameInfoWhenThumbnailJsonFails()
    {
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("apis.roblox.com/universes/v1/places/12345/universe")
            .RespondWithJson(new { universeId = 98765L });
        handler.WhenGet("games.roblox.com/v1/games?universeIds=98765")
            .RespondWithJson(new { data = new[] { new { name = "Valid Experience" } } });
        handler.WhenGet("thumbnails.roblox.com/v1/games/icons")
            .RespondWithString("{broken-json", "application/json", HttpStatusCode.OK);

        using var auth = new RobloxAuthService(handler.ToHttpClient());
        var info = await auth.GetGameInfoByPlaceIdAsync(12345);

        info.Should().NotBeNull();
        info!.PlaceId.Should().Be(12345);
        info.UniverseId.Should().Be(98765);
        info.Name.Should().Be("Valid Experience");
        info.ThumbnailUrl.Should().BeNull();
    }

    [Theory]
    [InlineData("fe80::1%eth0", false)]
    [InlineData("::1%0", false)]
    [InlineData("2001:4860:4860::8888%12", false)]
    [InlineData("2001:4860:4860::8888", true)]
    [InlineData("8.8.8.8", true)]
    public void RoValraService_IsPublicRoutableIp_RejectsPercentZoneIds(string ip, bool expected)
    {
        bool ok = RoValraService.IsPublicRoutableIp(ip, out var parsed);

        ok.Should().Be(expected);
        if (!expected)
        {
            parsed.Should().BeNull();
        }
        else
        {
            parsed.Should().NotBeNull();
        }
    }

    [Fact]
    public void AppServiceConfiguration_RegistersAllM2AndM3ServicesAndConfiguresFlagImageService()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();

        try
        {
            using var services = AppServiceConfiguration.CreateCoreServices(paths, initializeGlobalEnvironment: false);

            services.HttpClientFactory.Should().NotBeNull();
            FlagImageService.ConfiguredHttpClientFactory.Should().BeSameAs(services.HttpClientFactory);
            services.WasapiAudioController.Should().NotBeNull();
            services.ProcessErgonomicsService.Should().NotBeNull();
            services.FastFlagManager.Should().NotBeNull();
            services.FastFlagInspectorService.Should().NotBeNull();
            services.ModPackService.Should().NotBeNull();
            services.ExperienceProfileService.Should().NotBeNull();
            services.RoValraService.Should().NotBeNull();

            var orchestrator = AppServiceConfiguration.CreateBootstrapperOrchestrator(services);
            orchestrator.Matchmaking.Should().BeSameAs(services.RoValraService);
            services.LaunchCoordinator.Should().BeSameAs(orchestrator.LaunchCoordinator);

            var vm = AppServiceConfiguration.CreateMainWindowViewModel(services);
            vm.Studio.Should().NotBeNull();
            vm.Companion.Should().NotBeNull();
            vm.Dispose();
        }
        finally
        {
            FlagImageService.ConfigureHttpClientFactory(null);
        }
    }

    [Fact]
    public async Task FlagImageService_UsesConfiguredProbeHttpClientFactory()
    {
        using var scope = GlobalPathsScope.CreateTemporary();
        var handler = new MockHttpMessageHandler();
        byte[] validPng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03];
        handler.WhenGet("flagcdn.com/w40/zz.png").RespondWithBytes(validPng, "image/png");
        var spyFactory = new SpyHttpClientFactory(handler);

        try
        {
            FlagImageService.ConfigureHttpClientFactory(spyFactory);
            byte[]? result = await FlagImageService.GetFlagPngBytesAsync("ZZ");

            result.Should().Equal(validPng);
            spyFactory.RequestedProfileNames.Should().Contain(AppHttpClientNames.Probe);
        }
        finally
        {
            FlagImageService.ConfigureHttpClientFactory(null);
        }
    }

    [Fact]
    public async Task AppServices_And_SingleInstanceIpc_DisposeAsync_CompleteNonBlocking()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();

        var services = AppServiceConfiguration.CreateCoreServices(paths, initializeGlobalEnvironment: false);
        var ipc = new SingleInstanceIpc(
            mutexName: $@"Local\BBBS_M41_TestMutex_{Guid.NewGuid():N}",
            pipeName: $"BBBS_M41_TestPipe_{Guid.NewGuid():N}");
        ipc.TryAcquirePrimary().Should().BeTrue();
        ipc.StartPipeServer();
        services.Ipc = ipc;

        await services.DisposeAsync();
        await ipc.DisposeAsync();

        // Sync Dispose on fresh AppServices also returns cleanly without blocking
        using var syncServices = AppServiceConfiguration.CreateCoreServices(paths, initializeGlobalEnvironment: false);
        syncServices.Dispose();
    }

    [Fact]
    public void GlobalHotkeyService_StaLifecycle_InitializesReloadsAndDisposesCleanly()
    {
        StaWpfRunner.Run(() =>
        {
            var window = new Window
            {
                Width = 120,
                Height = 120,
                Left = -8000,
                Top = -8000,
                ShowInTaskbar = false,
                ShowActivated = false
            };

            using var svc = new GlobalHotkeyService(Logger.Current, window.Dispatcher);
            try
            {
                window.Show();
                svc.Initialize();
                svc.ReloadFromSettings(new Settings
                {
                    EnableQuickSwitcherHotkey = false,
                    EnableCycleWindowHotkey = false,
                    EnableCyclePreviousWindowHotkey = false,
                    EnableDirectSlotHotkeys = false,
                    Companion = new CompanionSettings
                    {
                        HudHotkey = string.Empty,
                        CommandBarHotkey = string.Empty
                    }
                });
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public async Task DecomposedViewModels_PerformZeroConstructorIo_AndLoadOnInitializeAsync()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            var paths = new PathProvider(_tempDir);
            paths.EnsureDirectoriesExist();
            var settings = new Settings();
            var stateMgr = new JsonManager<State>(paths.StateFile);
            var globalSettingsMgr = new GlobalSettingsManager(paths.RobloxGlobalSettings);
            var guard = new GlobalSettingsGuard(globalSettingsMgr, paths.Base);
            var fastFlagMgr = new FastFlagManager(paths.GetClientSettingsPath());

            var accountStore = new SpyAccountStore(
            [
                new RobloxAccount { Id = Guid.NewGuid(), Username = "ZeroIoUser", DisplayName = "ZeroIo", UserId = 42, Cookie = "c" }
            ]);
            var targetStore = new SpyJoinTargetStore(
            [
                new SavedJoinTarget { Id = Guid.NewGuid(), Name = "Lobby", TargetInput = "1818" }
            ]);
            var modPackService = new SpyModPackService();
            var inspector = new SpyFastFlagInspector();
            var experienceService = new ExperienceProfileService(() => settings, paths.GetClientSettingsPath(), globalSettingsMgr, paths.Base);
            var historyStore = new SpySessionHistoryStore();
            var timerService = new SessionTimerService(notesDirectory: Path.Combine(_tempDir, "Notes"));
            var handler = new MockHttpMessageHandler();
            using var roValra = new RoValraService(new SpyHttpClientFactory(handler), new StubPingProbe(20), Logger.Current);
            var audio = new WasapiAudioController(new FakeAudioSessionProvider());
            var ergonomics = new ProcessErgonomicsService(new FakeErgonomicsInterop());

            using var accountList = new AccountListViewModel(paths, accountStore, (_, _) => { }, _ => { }, () => false, () => []);
            using var joinTarget = new JoinTargetViewModel(targetStore, stateMgr, (_, _) => { }, _ => { }, () => false, () => []);
            using var monitor = new MultiInstanceMonitorViewModel(settings, null, null, null, (_, _) => { }, _ => { });
            using var launch = new AccountLaunchViewModel(settings, accountStore, null, null, null, guard, TimeSpan.Zero, (_, _) => { }, () => string.Empty, () => false, () => { }, () => { }, () => { });
            var studio = new StudioViewModel(settings, paths, fastFlagMgr, inspector, modPackService, experienceService);
            using var companion = new CompanionViewModel(settings, null, timerService, historyStore, roValra, audio, ergonomics);
            using var accountsFacade = new AccountsViewModel(
                settings, paths, accountStore, targetStore, null, null, null, globalSettingsMgr, stateMgr,
                (_, _) => { }, globalSettingsGuard: guard, loadSynchronously: false);
            using var mainVm = new MainWindowViewModel(
                settings,
                accountStore,
                paths: paths,
                globalSettingsManager: globalSettingsMgr,
                stateManager: stateMgr,
                joinTargetStore: targetStore,
                fastFlagManager: fastFlagMgr,
                fastFlagInspector: inspector,
                modPackService: modPackService,
                experienceProfileService: experienceService,
                sessionTimerService: timerService,
                sessionHistoryStore: historyStore,
                roValraService: roValra,
                wasapiAudioController: audio,
                processErgonomicsService: ergonomics,
                loadSynchronously: false);

            accountStore.LoadCalls.Should().Be(0);
            targetStore.LoadCalls.Should().Be(0);
            modPackService.DiscoverCalls.Should().Be(0);
            inspector.ListCalls.Should().Be(0);
            historyStore.GetRecentCalls.Should().Be(0);

            mainVm.NavigationTabs.Should().Equal("Home", "Accounts", "Studio", "Companion", "Settings");
            mainVm.SelectedWorkspace.Should().Be("Home");

            await accountList.InitializeAsync();
            await joinTarget.InitializeAsync();
            await monitor.InitializeAsync();
            await studio.InitializeAsync();
            await companion.InitializeAsync();
            await mainVm.InitializeAsync();

            accountList.AccountItems.Should().HaveCount(1);
            joinTarget.SavedTargets.Should().HaveCount(1);
            accountStore.LoadCalls.Should().BeGreaterThanOrEqualTo(1);
            targetStore.LoadCalls.Should().BeGreaterThanOrEqualTo(1);
            modPackService.DiscoverCalls.Should().BeGreaterThanOrEqualTo(1);
            inspector.ListCalls.Should().BeGreaterThanOrEqualTo(1);
            historyStore.GetRecentCalls.Should().BeGreaterThanOrEqualTo(1);
        });
    }

    [Fact]
    public async Task AccountLaunchViewModel_RoutesThroughILaunchCoordinator_AndDoesNotDeadlockRealOrchestrator()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();
        var settings = new Settings { MultiInstanceEnabled = false };
        var globalSettingsMgr = new GlobalSettingsManager(paths.RobloxGlobalSettings);
        var guard = new GlobalSettingsGuard(globalSettingsMgr, paths.Base);
        var mockCoordinator = new RecordingLaunchCoordinator();
        var account = new RobloxAccount { Id = Guid.NewGuid(), Username = "CoordUser", UserId = 7, Cookie = "cookie" };

        using var vmWithMock = new AccountLaunchViewModel(
            settings,
            null,
            null,
            null,
            null,
            guard,
            TimeSpan.Zero,
            (_, _) => { },
            () => "1818",
            () => false,
            () => { },
            () => { },
            () => { },
            launchCoordinator: mockCoordinator);

        int count = await vmWithMock.LaunchAccountsSequentiallyAsync([new AccountItem(account)]);
        count.Should().Be(1);
        mockCoordinator.Requests.Should().HaveCount(1);
        mockCoordinator.Requests[0].Account!.Username.Should().Be("CoordUser");

        // Real BootstrapperOrchestrator uses SemaphoreSlim(1,1) in LaunchCoordinator; verify non-reentrant batch path completes without deadlock
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.MultiInstanceEnabled = false;
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var authMockHandler = new MockHttpMessageHandler();
        authMockHandler.WhenPost("auth.roblox.com/v1/authentication-ticket")
            .RespondWithStatus(HttpStatusCode.Unauthorized);
        using var auth = new RobloxAuthService(authMockHandler.ToHttpClient());
        using var orchestrator = new BootstrapperOrchestrator(
            paths,
            settingsMgr,
            stateMgr,
            robloxStateMgr,
            multiInstanceController: new StubMultiInstanceController(),
            authService: auth,
            pipelineSteps: [new PreparedStep(paths, "version-m41-test")],
            httpClient: authMockHandler.ToHttpClient());

        using var vmWithReal = new AccountLaunchViewModel(
            settingsMgr.Prop,
            null,
            orchestrator.MultiInstanceController,
            orchestrator.ProcessSupervisor,
            orchestrator,
            guard,
            TimeSpan.Zero,
            (_, _) => { },
            () => "1818",
            () => false,
            () => { },
            () => { },
            () => { },
            launchCoordinator: orchestrator.LaunchCoordinator);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var (success, lastResult) = await vmWithReal.LaunchAccountsSequentiallyCoreAsync([new AccountItem(account)], cts.Token);
        success.Should().Be(0);
        lastResult.Should().NotBeNull();
        lastResult!.Success.Should().BeFalse();
    }

    [Fact]
    public async Task LaunchSettings_WindowIntegrations_ThemeService_And_AsyncRelayCommand_ContractsWork()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();
        var settings = new Settings();
        var globalSettingsMgr = new GlobalSettingsManager(paths.RobloxGlobalSettings);
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        var installer = new InstallerService(paths, stateMgr);
        var logger = new Logger();
        var mirrorSelector = new FixedMirrorSelector("https://cdn.example.invalid");

        var launchVm = new LaunchSettingsViewModel(
            settings, paths, globalSettingsMgr, stateMgr, robloxStateMgr, installer, (_, _) => { },
            mirrorSelector: mirrorSelector, logger: logger);

        launchVm.AppVersion.Should().StartWith("2.1.");

        launchVm.ShowLauncherTrayIcon = false;
        settings.ShowLauncherTrayIcon.Should().BeFalse();

        var changedProps = new List<string?>();
        launchVm.PropertyChanged += (_, e) => changedProps.Add(e.PropertyName);
        launchVm.CheckForAppUpdates = false;
        launchVm.CheckForAppUpdates.Should().BeFalse();
        changedProps.Should().Contain(nameof(LaunchSettingsViewModel.CheckForAppUpdates));

        logger.Info("M4Test", "Sample diagnostic line");
        launchVm.DeveloperMode = true;
        logger.MinLevel.Should().Be(LogLevel.Debug);
        launchVm.LiveLogEntries.Should().Contain(line => line.Contains("Sample diagnostic line", StringComparison.Ordinal));
        launchVm.DeveloperMode = false;
        logger.MinLevel.Should().Be(LogLevel.Info);

        launchVm.Locale = "zh-tw";
        launchVm.ForceRobloxLanguage = true;
        launchVm.EffectiveRobloxLocalePreview.Should().Be("zh_tw");

        await launchVm.TestFastestCdnMirrorAsync();
        mirrorSelector.CallCount.Should().Be(1);
        launchVm.CdnTestResult.Should().Contain("https://cdn.example.invalid");

        using var wiVm = new WindowAndIntegrationsViewModel(settings, paths, (_, _) => { });
        wiVm.DiscordClientId = "999888777";
        settings.DiscordClientId.Should().Be("999888777");
        wiVm.CurrentThemeMode = ThemeMode.Light;
        settings.ThemeMode.Should().Be(ThemeMode.Light);
        wiVm.CustomThemeName = "MyCustomTheme";
        settings.CustomThemeName.Should().Be("MyCustomTheme");

        ThemeService.ResolveApplicationTheme(ThemeMode.Light).Should().Be(ApplicationTheme.Light);
        ThemeService.ResolveApplicationTheme(ThemeMode.Dark).Should().Be(ApplicationTheme.Dark);
        ThemeService.ResolveApplicationTheme(ThemeMode.System, SystemTheme.Light).Should().Be(ApplicationTheme.Light);
        ThemeService.ResolveApplicationTheme(ThemeMode.System, SystemTheme.Dark).Should().Be(ApplicationTheme.Dark);

        Exception? capturedEx = null;
        var cmdDone = new TaskCompletionSource();
        var asyncCmd = new AsyncRelayCommand(
            () => throw new InvalidOperationException("boom"),
            onException: ex =>
            {
                capturedEx = ex;
                cmdDone.TrySetResult();
            });
        asyncCmd.Execute(null);
        await cmdDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        capturedEx.Should().BeOfType<InvalidOperationException>().Which.Message.Should().Be("boom");
    }

    [Fact]
    public void MainWindowViewModel_RefreshAndClearLiveLogs_DoesNotMarkUnsavedChanges()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();
        var settings = new Settings { DeveloperMode = false };
        var logger = new Logger();
        logger.Info("M4Test", "Initial log entry");

        using var mainVm = new MainWindowViewModel(
            settings,
            paths: paths,
            logger: logger,
            loadSynchronously: false);

        mainVm.HasUnsavedChanges.Should().BeFalse();
        mainVm.HasPendingChanges.Should().BeFalse();

        mainVm.LaunchSettings.RefreshLiveLogs();
        mainVm.LaunchSettings.LiveLogEntries.Should().Contain(line => line.Contains("Initial log entry", StringComparison.Ordinal));
        mainVm.LaunchSettings.LiveLogText.Should().Contain("Initial log entry");
        mainVm.HasUnsavedChanges.Should().BeFalse();
        mainVm.HasPendingChanges.Should().BeFalse();

        mainVm.LaunchSettings.ClearLiveLogs();
        mainVm.LaunchSettings.LiveLogEntries.Should().BeEmpty();
        mainVm.LaunchSettings.LiveLogText.Should().BeEmpty();
        mainVm.HasUnsavedChanges.Should().BeFalse();
        mainVm.HasPendingChanges.Should().BeFalse();
    }

    [Fact]
    public async Task StudioViewModel_ManagesProfilesModPackConflictsSoundPreviewsAndFastFlagSnapshots()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();
        var settings = new Settings();
        var globalSettingsMgr = new GlobalSettingsManager(paths.RobloxGlobalSettings);
        var fastFlagMgr = new FastFlagManager(paths.GetClientSettingsPath());
        var inspector = new FastFlagInspectorService(fastFlagMgr, Path.Combine(_tempDir, "FlagSnapshots"));

        string packsDir = Path.Combine(_tempDir, "ModPacks");
        string overlayDir = Path.Combine(_tempDir, "PackOverlay");
        CreateModPack(packsDir, "pack_a", "Pack A", "content/fonts/test.ttf", [1, 2, 3]);
        CreateModPack(packsDir, "pack_b", "Pack B", "content/fonts/test.ttf", [4, 5, 6]);
        var modPackSvc = new ModPackService(packsDir, overlayDir, () => settings.SelectedSoundPack);
        var experienceSvc = new ExperienceProfileService(() => settings, paths.GetClientSettingsPath(), globalSettingsMgr, _tempDir);

        var studio = new StudioViewModel(settings, paths, fastFlagMgr, inspector, modPackSvc, experienceSvc);
        await studio.InitializeAsync();

        // Profiles + duplicate guard + default profile
        var p1 = new ExperienceProfile { Name = "Obby", PlaceId = 1001 };
        studio.SaveExperienceProfile(p1, out _).Should().BeTrue();
        studio.SetDefaultExperienceProfile(p1.Id);
        settings.ActiveDefaultProfileId.Should().Be(p1.Id);
        studio.ResolveProfileForPlace(1001)!.Id.Should().Be(p1.Id);

        var duplicate = new ExperienceProfile { Name = "Dup", PlaceId = 1001 };
        studio.SaveExperienceProfile(duplicate, out string? dupErr).Should().BeFalse();
        dupErr.Should().NotBeNullOrEmpty();

        // ModPacks + conflicts
        studio.ModPacks.Should().HaveCount(2);
        await studio.SetModPackEnabledAsync(studio.ModPacks[0], true);
        await studio.SetModPackEnabledAsync(studio.ModPacks[1], true);
        studio.ModConflicts.Should().ContainSingle(c => !c.IsIdenticalHash && c.RelativePath.EndsWith("test.ttf", StringComparison.OrdinalIgnoreCase));
        await studio.MoveModPackAsync(1, -1);

        // Sound preview stream
        studio.AvailableSoundPacks.Should().Contain(s => s.Preset == SoundPackPreset.OldJump && s.HasPreviewAudio);
        using (var previewStream = studio.OpenSoundPreview(SoundPackPreset.OldJump))
        {
            previewStream.Should().NotBeNull();
            previewStream!.Length.Should().BeGreaterThan(0);
        }

        // FastFlag catalog mutual exclusion + snapshot lifecycle
        var d3d11 = FastFlagPresetCatalog.All.First(e => e.PresetKey == "Rendering.Mode.D3D11");
        var vulkan = FastFlagPresetCatalog.All.First(e => e.PresetKey == "Rendering.Mode.Vulkan");
        studio.ApplyCatalogPreset(d3d11);
        fastFlagMgr.GetFlag("FFlagDebugGraphicsPreferD3D11").Should().Be(true);
        studio.ApplyCatalogPreset(vulkan);
        fastFlagMgr.GetFlag("FFlagDebugGraphicsPreferD3D11").Should().BeNull();
        fastFlagMgr.GetFlag("FFlagDebugGraphicsPreferVulkan").Should().Be(true);

        var snap = await studio.CreateSnapshotAsync("Baseline");
        studio.Snapshots.Should().ContainSingle(s => s.SnapshotId == snap.SnapshotId);
        fastFlagMgr.RemoveFlag("FFlagDebugGraphicsPreferVulkan");
        await studio.RestoreSnapshotAsync(snap.SnapshotId);
        fastFlagMgr.GetFlag("FFlagDebugGraphicsPreferVulkan").Should().Be(true);
        (await studio.DeleteSnapshotAsync(snap.SnapshotId)).Should().BeTrue();
    }

    [Fact]
    public async Task CompanionViewModel_WiresAllCompanionSettingsTimersAudioErgonomicsAndRoValra()
    {
        var paths = new PathProvider(_tempDir);
        paths.EnsureDirectoriesExist();
        var settings = new Settings();
        var historyStore = new SessionHistoryStore(Path.Combine(_tempDir, "SessionHistory.json"));
        await historyStore.RecordSessionStartAsync(new SessionHistoryEntry
        {
            SessionId = "s1",
            PlaceId = 1818,
            GameName = "Classic Crossroads",
            AccountUsername = "Tester"
        });

        var timerService = new SessionTimerService(notesDirectory: Path.Combine(_tempDir, "PlaceNotes"));
        var audioFake = new FakeAudioSessionProvider();
        audioFake.SeedSession(111, isMuted: false);
        audioFake.SeedSession(222, isMuted: false);
        var audio = new WasapiAudioController(audioFake);
        var ergoFake = new FakeErgonomicsInterop();
        var ergonomics = new ProcessErgonomicsService(ergoFake);

        var httpHandler = new MockHttpMessageHandler();
        httpHandler.WhenGet("games.roblox.com/v1/games/1818/servers/0")
            .RespondWithJson(new
            {
                nextPageCursor = (string?)null,
                data = new[]
                {
                    new { id = "srv-high", playing = 4, maxPlayers = 10, ping = 120, fps = 59.9 },
                    new { id = "srv-low", playing = 3, maxPlayers = 10, ping = 25, fps = 60.0 }
                }
            });
        var spyFactory = new SpyHttpClientFactory(httpHandler);
        using var roValra = new RoValraService(
            spyFactory.CreateClient(AppHttpClientNames.RobloxApi),
            new StubPingProbe(18),
            Logger.Current,
            clientLatitude: null,
            clientLongitude: null,
            tcpRttProbe: (_, _, _, _) => Task.FromResult<int?>(18));

        using var mainVm = new MainWindowViewModel(
            settings,
            paths: paths,
            sessionTimerService: timerService,
            sessionHistoryStore: historyStore,
            roValraService: roValra,
            wasapiAudioController: audio,
            processErgonomicsService: ergonomics,
            loadSynchronously: false);
        var companion = mainVm.Companion;
        await companion.InitializeAsync();

        // All 10 CompanionSettings properties + dirty tracking
        companion.HudEnabled = true;
        companion.HudHotkey = "Ctrl+Alt+J";
        companion.CommandBarHotkey = "Ctrl+Alt+L";
        companion.HudOpacity = 0.75;
        companion.HudCorner = HudCorner.BottomLeft;
        companion.AutoMuteBackgroundInstances = true;
        companion.ActiveInstancePriority = ProcessPriorityClass.AboveNormal;
        companion.BackgroundInstanceEcoQoS = true;
        companion.AutoBorderlessOnLaunch = true;
        companion.ComplianceAcknowledged = true;

        settings.Companion.HudEnabled.Should().BeTrue();
        settings.Companion.HudHotkey.Should().Be("Ctrl+Alt+J");
        settings.Companion.CommandBarHotkey.Should().Be("Ctrl+Alt+L");
        settings.Companion.HudOpacity.Should().Be(0.75);
        settings.Companion.HudCorner.Should().Be(HudCorner.BottomLeft);
        settings.Companion.AutoMuteBackgroundInstances.Should().BeTrue();
        settings.Companion.ActiveInstancePriority.Should().Be(ProcessPriorityClass.AboveNormal);
        settings.Companion.BackgroundInstanceEcoQoS.Should().BeTrue();
        settings.Companion.AutoBorderlessOnLaunch.Should().BeTrue();
        settings.Companion.ComplianceAcknowledged.Should().BeTrue();
        mainVm.HasPendingChanges.Should().BeTrue();

        // Timers & Place notes
        var sw = companion.StartStopwatch("Farm");
        companion.PauseTimer(sw.TimerId).Should().BeTrue();
        companion.ResumeTimer(sw.TimerId).Should().BeTrue();
        companion.ResetTimer(sw.TimerId).Should().BeTrue();
        companion.RemoveTimer(sw.TimerId).Should().BeTrue();
        companion.SetPlaceNote(1818, "Bring rocket launcher");
        companion.GetPlaceNote(1818).Should().Be("Bring rocket launcher");

        // WASAPI + ProcessErgonomics
        await companion.EnforceFocusAutoMuteAsync(111, [111, 222]);
        (await companion.IsProcessMutedAsync(111)).Should().BeFalse();
        (await companion.IsProcessMutedAsync(222)).Should().BeTrue();
        await companion.ApplyProcessProfileFromSettingsAsync(222, isFocused: false);
        ergoFake.LastPid.Should().Be(222);
        ergoFake.LastPriority.Should().Be(ProcessPriorityClass.BelowNormal);
        ergoFake.LastEcoQoS.Should().BeTrue();

        // History + RoValra server browser / RTT probe / hop
        companion.RecentSessions.Should().ContainSingle(s => s.SessionId == "s1");
        var page = await companion.BrowsePublicServersAsync(1818);
        page.Servers.Should().HaveCount(2);
        companion.PublicServers.Should().HaveCount(2);
        (await companion.ProbeEndpointRttAsync("1.1.1.1")).Should().Be(18);
        var hop = await companion.FindLowestPingServerAsync(1818, currentJobId: "srv-high");
        hop.Should().NotBeNull();
        hop!.ServerId.Should().Be("srv-low");
    }

    private static void CreateModPack(string root, string id, string name, string relativePath, byte[] bytes)
    {
        string packDir = Path.Combine(root, id);
        Directory.CreateDirectory(packDir);
        File.WriteAllText(
            Path.Combine(packDir, "pack.json"),
            $$"""{"id":"{{id}}","name":"{{name}}","version":"1.0.0","author":"Test"}""");
        string filePath = Path.Combine(packDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllBytes(filePath, bytes);
    }

    private sealed class SpyHttpClientFactory(MockHttpMessageHandler handler) : IAppHttpClientFactory
    {
        public ConcurrentBag<string> RequestedProfileNames { get; } = new();

        public HttpClient CreateClient(string name = AppHttpClientNames.Default)
        {
            RequestedProfileNames.Add(name);
            return handler.ToHttpClient(disposeHandler: false);
        }
    }

    private sealed class SpyAccountStore(IReadOnlyList<RobloxAccount> accounts) : IDpapiAccountStore
    {
        public int LoadCalls { get; private set; }
        public string FilePath => "spy-accounts.dat";

        public IReadOnlyList<RobloxAccount> LoadAll() { LoadCalls++; return accounts; }
        public Task<IReadOnlyList<RobloxAccount>> LoadAllAsync(CancellationToken ct = default) { LoadCalls++; return Task.FromResult(accounts); }
        public void SaveAll(IEnumerable<RobloxAccount> list) { }
        public Task SaveAllAsync(IEnumerable<RobloxAccount> list, CancellationToken ct = default) => Task.CompletedTask;
        public RobloxAccount Upsert(RobloxAccount account) => account;
        public Task<RobloxAccount> UpsertAsync(RobloxAccount account, CancellationToken ct = default) => Task.FromResult(account);
        public bool Delete(Guid id) => false;
        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(false);
        public RobloxAccount? GetById(Guid id) => accounts.FirstOrDefault(a => a.Id == id);
        public RobloxAccount? GetMetadataByUserId(long userId) => null;
    }

    private sealed class SpyJoinTargetStore(IReadOnlyList<SavedJoinTarget> targets) : IJoinTargetStore
    {
        public int LoadCalls { get; private set; }
        public string FilePath => "spy-targets.json";

        public IReadOnlyList<SavedJoinTarget> LoadAll() { LoadCalls++; return targets; }
        public Task<IReadOnlyList<SavedJoinTarget>> LoadAllAsync(CancellationToken ct = default) { LoadCalls++; return Task.FromResult(targets); }
        public void SaveAll(IEnumerable<SavedJoinTarget> list) { }
        public Task SaveAllAsync(IEnumerable<SavedJoinTarget> list, CancellationToken ct = default) => Task.CompletedTask;
        public void Upsert(SavedJoinTarget target) { }
        public Task UpsertAsync(SavedJoinTarget target, CancellationToken ct = default) => Task.CompletedTask;
        public bool Delete(Guid id) => false;
        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class SpyModPackService : IModPackService
    {
        public int DiscoverCalls { get; private set; }
        public Task<IReadOnlyList<ModPackInfo>> DiscoverPacksAsync(CancellationToken ct = default)
        {
            DiscoverCalls++;
            return Task.FromResult<IReadOnlyList<ModPackInfo>>(Array.Empty<ModPackInfo>());
        }
        public Task<IReadOnlyList<ModConflict>> DetectConflictsAsync(IEnumerable<ModPackConfig> orderedEnabledPacks, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModConflict>>(Array.Empty<ModConflict>());
        public Task ApplyOrderedPacksAsync(IEnumerable<ModPackConfig> orderedEnabledPacks, IEnumerable<int> activeRobloxPids, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class SpyFastFlagInspector : IFastFlagInspectorService
    {
        public int ListCalls { get; private set; }
        public FastFlagInspectionResult InspectFlag(string key, object? value) =>
            new(key, value, FastFlagSafetyLevel.AllowlistSafe, FastFlagType.Boolean);
        public IReadOnlyList<FastFlagDiffEntry> ComputeDiff(IReadOnlyDictionary<string, object?> current, IReadOnlyDictionary<string, object?> proposed) =>
            Array.Empty<FastFlagDiffEntry>();
        public Task<FastFlagSnapshot> CreateSnapshotAsync(string label, CancellationToken ct = default) =>
            Task.FromResult(new FastFlagSnapshot(Guid.NewGuid().ToString("N"), label, DateTimeOffset.UtcNow, 0, string.Empty));
        public Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<FastFlagSnapshot>> ListSnapshotsAsync(CancellationToken ct = default)
        {
            ListCalls++;
            return Task.FromResult<IReadOnlyList<FastFlagSnapshot>>(Array.Empty<FastFlagSnapshot>());
        }
    }

    private sealed class SpySessionHistoryStore : ISessionHistoryStore
    {
        public int GetRecentCalls { get; private set; }
        public Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default) => Task.CompletedTask;
        public Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStart, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default)
        {
            GetRecentCalls++;
            return Task.FromResult<IReadOnlyList<SessionHistoryEntry>>(Array.Empty<SessionHistoryEntry>());
        }
    }

    private sealed class RecordingLaunchCoordinator : ILaunchCoordinator
    {
        public List<LaunchRequest> Requests { get; } = new();

        public Task<LaunchExecutionResult> LaunchAsync(LaunchRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new LaunchExecutionResult(true, new LaunchResult(true, string.Empty, request.Target ?? new LaunchTarget(LaunchTargetKind.Standard, null), DateTimeOffset.UtcNow, 999), 999, null));
        }
    }

    private sealed class StubMultiInstanceController : IMultiInstanceController
    {
        public MultiInstanceStatus Enable() => new(true, false, false, [], null);
        public MultiInstanceStatus Disable() => new(false, false, false, [], null);
        public MultiInstanceStatus GetStatus() => new(false, false, false, [], null);
        public void Dispose() { }
    }

    private sealed class PreparedStep(IPaths paths, string versionGuid) : IBootstrapPipelineStep
    {
        public string StepName => "PreparedStep";
        public Task ExecuteAsync(BootstrapPipelineContext context, CancellationToken ct = default)
        {
            string versionDir = paths.GetVersionDirectory(versionGuid);
            Directory.CreateDirectory(versionDir);
            context.ResolvedVersionGuid = versionGuid;
            context.TargetVersionDirectory = versionDir;
            return Task.CompletedTask;
        }
    }

    private sealed class FixedMirrorSelector(string url) : ICdnMirrorSelector
    {
        public int CallCount { get; private set; }
        public Task<string> SelectFastestMirrorAsync(IEnumerable<string> mirrorUrls, HttpClient? client = null, TimeSpan? timeout = null, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(url);
        }
        public Task<string> ResolveOptimalCdnUrlAsync(CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(url);
        }
    }

    private sealed class StubPingProbe(int rttMs) : IPingProbe
    {
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<int?>(rttMs);
    }

    private sealed class FakeAudioSessionProvider : IAudioSessionProvider
    {
        private sealed class FakeAudioSessionHandle(int pid, FakeAudioSessionProvider owner) : IAudioSessionControlHandle
        {
            public int Pid => pid;
            public string SessionInstanceId => $"fake-session-{pid}";
            public bool GetMute() => owner._muted[pid];
            public void SetMute(bool muted) => owner._muted[pid] = muted;
        }

        private readonly Dictionary<int, bool> _muted = new();
        public void SeedSession(int pid, bool isMuted) => _muted[pid] = isMuted;
        public IReadOnlyList<IAudioSessionControlHandle> GetActiveRenderSessions(CancellationToken ct = default) =>
            _muted.Keys.Select(pid => (IAudioSessionControlHandle)new FakeAudioSessionHandle(pid, this)).ToList();
    }

    private sealed class FakeErgonomicsInterop : IProcessErgonomicsInterop
    {
        public int LastPid { get; private set; }
        public ProcessPriorityClass LastPriority { get; private set; }
        public bool LastEcoQoS { get; private set; }

        public bool TryApplyPriorityAndEcoQoS(int pid, ProcessPriorityClass priority, bool ecoQoS, out int win32Error)
        {
            LastPid = pid;
            LastPriority = priority;
            LastEcoQoS = ecoQoS;
            win32Error = 0;
            return true;
        }
    }
}
