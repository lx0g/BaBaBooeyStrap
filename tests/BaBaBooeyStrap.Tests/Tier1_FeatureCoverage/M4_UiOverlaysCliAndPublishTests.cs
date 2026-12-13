using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Xml.Linq;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.FastFlags;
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

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Collection("LocalizationSingleton")]
public sealed class M4_UiOverlaysCliAndPublishTests : IDisposable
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
            rootContent.LayoutTransform = Transform.Identity;
            window.Content = rootContent;
        }
    }

    private static MainWindowViewModel CreateAuditedViewModel(TestSandboxPaths sandbox, bool loadSynchronously = true)
    {
        var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
        settingsMgr.Prop.ReducedMotion = true;
        settingsMgr.Prop.DeveloperMode = true;

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
        accountStore.Upsert(new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "E2EPlayerOne",
            DisplayName = "E2E Player One",
            UserId = 1001,
            Cookie = "cookie_1001",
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

        return new MainWindowViewModel(
            settingsMgr.Prop,
            accountStore: accountStore,
            paths: sandbox,
            stateManager: stateMgr,
            robloxStateManager: robloxStateMgr,
            joinTargetStore: targetStore,
            settingsManager: settingsMgr,
            loadSynchronously: loadSynchronously);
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

    // =========================================================================
    // Feature 15: R2 Pure Custom WPF Shell, Palettes, Acrylic & ReducedMotion
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public async Task F15_MainWindow_HostedAcrossUiSkinsAndSizes_PassesWpfLayoutAuditorWithZeroBindingWarnings()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            settingsMgr.Prop.DeveloperMode = true;
            var stateMgr = new JsonManager<State>(sandbox.StateFile);

            foreach (var (w, h, dpi) in new[] { (720d, 520d, 1.0d), (1200d, 780d, 1.25d), (1200d, 780d, 1.5d) })
            {
                using var vm = CreateAuditedViewModel(sandbox);
                var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
                {
                    Width = w / dpi,
                    Height = h / dpi,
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

                    foreach (var skin in Enum.GetValues<UiStyle>())
                    {
                        string patchRes = await window.Bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new
                        {
                            id = $"f15-{skin}",
                            method = "settings.patch",
                            @params = new { uiStyle = skin.ToString() }
                        }));
                        patchRes.Should().Contain("\"ok\":true");
                        StaWpfRunner.PumpDispatcher(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        AssertMainWindowLayoutClean(window, LocalizationService.EnglishTag, w, h, dpi);
                    }
                }
                finally
                {
                    window.ForceClose();
                }
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_ThemePalettes_AllFivePalettesAcrossModes_UpdateDistinctWorkspaceBrushes()
    {
        StaWpfRunner.Run(() =>
        {
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, stateManager: stateMgr);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
            {
                Width = 960,
                Height = 640,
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
                foreach (ThemeMode mode in Enum.GetValues<ThemeMode>())
                {
                    vm.WindowIntegrations.CurrentThemeMode = mode;
                    StaWpfRunner.PumpDispatcher();
                    settingsMgr.Prop.ThemeMode.Should().Be(mode);

                    foreach (ThemePalette palette in Enum.GetValues<ThemePalette>())
                    {
                        vm.WindowIntegrations.CurrentPalette = palette;
                        StaWpfRunner.PumpDispatcher();
                        settingsMgr.Prop.ThemePalette.Should().Be(palette);

                        var accent = ((SolidColorBrush)window.Resources["WorkspaceAccentBrush"]).Color;
                        var ink = ((SolidColorBrush)window.Resources["WorkspaceHeroInkBrush"]).Color;
                        accent.Should().NotBe(ink);
                        distinctAccents.Add(accent);
                    }
                }

                distinctAccents.Count.Should().BeGreaterThanOrEqualTo(5);
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_AcrylicBackdropAndOpacity_UpdatesCanvasAlphaAndWindowBackdropType()
    {
        StaWpfRunner.Run(() =>
        {
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, stateManager: stateMgr);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
            {
                Width = 960,
                Height = 640,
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

                vm.WindowIntegrations.UseAcrylicBackground = true;
                vm.WindowIntegrations.AcrylicBackgroundOpacity = 135;
                StaWpfRunner.PumpDispatcher();
                ((SolidColorBrush)window.Resources["WorkspaceCanvasBrush"]).Color.A.Should().Be(135);

                vm.WindowIntegrations.UseAcrylicBackground = false;
                StaWpfRunner.PumpDispatcher();
                ((SolidColorBrush)window.Resources["WorkspaceCanvasBrush"]).Color.A.Should().Be(255);
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_ReducedMotion_SyncsBidirectionallyWithAnimationIntensity()
    {
        StaWpfRunner.Run(() =>
        {
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, stateManager: stateMgr);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
            {
                Width = 960,
                Height = 640,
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

                vm.WindowIntegrations.CurrentAnimationIntensity.Should().Be(AnimationIntensity.Reduced);
                vm.WindowIntegrations.ReducedMotion = false;
                vm.WindowIntegrations.CurrentAnimationIntensity.Should().Be(AnimationIntensity.Showcase);
                vm.WindowIntegrations.CurrentAnimationIntensity = AnimationIntensity.MaxKinetic;
                vm.WindowIntegrations.ReducedMotion.Should().BeFalse();
                vm.WindowIntegrations.CurrentAnimationIntensity = AnimationIntensity.Reduced;
                vm.WindowIntegrations.ReducedMotion.Should().BeTrue();
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_LocalizationParity_EnglishAndTraditionalChineseCatalogs_RenderShellCleanly()
    {
        var en = LocalizationService.Instance.GetCatalog(LocalizationService.EnglishTag);
        var zh = LocalizationService.Instance.GetCatalog(LocalizationService.TraditionalChineseTag);
        en.Keys.Should().BeEquivalentTo(zh.Keys);
        en.Count.Should().BeGreaterThan(500);

        StaWpfRunner.Run(() =>
        {
            LocalizationService.Instance.ApplyLanguage(AppLanguage.TraditionalChinese);
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            settingsMgr.Prop.ReducedMotion = true;
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var vm = CreateAuditedViewModel(sandbox);

            var window = new MainWindow(vm, settingsMgr, stateMgr, paths: sandbox, skipWebViewInit: true)
            {
                Width = 720 / 1.5,
                Height = 520 / 1.5,
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            AttachSharedResources(window, LocalizationService.TraditionalChineseTag);

            try
            {
                window.Show();
                StaWpfRunner.PumpDispatcher();
                AssertMainWindowLayoutClean(window, LocalizationService.TraditionalChineseTag, 720, 520, 1.5);
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    // =========================================================================
    // Feature 16: Decomposed ViewModels & 100% Control Wiring
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F16")]
    public async Task F16_MainWindowViewModel_InitializeAsync_PopulatesAccountsStudioAndCompanion()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var vm = CreateAuditedViewModel(sandbox, loadSynchronously: false);

            await vm.InitializeAsync();

            vm.AccountManagement.AccountItems.Should().ContainSingle(a => a.Username == "E2EPlayerOne");
            vm.AccountManagement.SavedTargets.Should().ContainSingle(t => t.PlaceId == 1818);
            vm.Studio.PresetCatalog.Should().NotBeEmpty();
            vm.Studio.AvailableSoundPacks.Should().HaveCountGreaterThanOrEqualTo(5);
            vm.Companion.Timers.Should().BeEmpty();
        });
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F16")]
    public async Task F16_StudioViewModel_ProfilesModPacksSoundPreviewAndSnapshots_RoundTripsState()
    {
        using var sandbox = new TestSandboxPaths();
        string packDir = Path.Combine(sandbox.Base, "ModPacks", "pack-alpha");
        Directory.CreateDirectory(Path.Combine(packDir, "content", "textures"));
        File.WriteAllText(Path.Combine(packDir, "pack.json"), """{"id":"pack-alpha","name":"Pack Alpha","version":"1.0.0","author":"QA"}""");
        File.WriteAllText(Path.Combine(packDir, "content", "textures", "sky.dds"), "sky-data");

        using var vm = CreateAuditedViewModel(sandbox, loadSynchronously: false);
        await vm.Studio.InitializeAsync();

        var profile = new ExperienceProfile
        {
            Id = "prof-e2e",
            Name = "Arsenal Ranked",
            PlaceId = 286090429,
            PreferredSoundPack = SoundPackPreset.OldJump,
            EnabledModPackIds = ["pack-alpha"]
        };
        vm.Studio.SaveExperienceProfile(profile, out string? error).Should().BeTrue(error);
        vm.Studio.SetDefaultExperienceProfile(profile.Id);
        vm.Studio.ResolveProfileForPlace(286090429)?.Name.Should().Be("Arsenal Ranked");

        vm.Studio.ModPacks.Should().ContainSingle(p => p.Id == "pack-alpha");
        await vm.Studio.SetModPackEnabledAsync(vm.Studio.ModPacks[0], true);
        vm.Studio.ModPacks[0].Enabled.Should().BeTrue();

        using (Stream? audioStream = vm.Studio.OpenSoundPreview(SoundPackPreset.OldJump))
        {
            audioStream.Should().NotBeNull();
            audioStream!.Length.Should().BeGreaterThan(0);
        }

        var preset = vm.Studio.PresetCatalog.First(p => !string.IsNullOrWhiteSpace(p.MutualExclusionGroup));
        vm.Studio.ApplyCatalogPreset(preset);
        var snapshot = await vm.Studio.CreateSnapshotAsync("PreChange");
        vm.Studio.Snapshots.Should().Contain(s => s.SnapshotId == snapshot.SnapshotId);
        await vm.Studio.RestoreSnapshotAsync(snapshot.SnapshotId);
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F16")]
    public async Task F16_SystemLogsTrayDiscordAndDeveloperMode_WiredViaBridgeAndViewModels()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            using var vm = CreateAuditedViewModel(sandbox);
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var bridge = new BaBaBooeyStrap.App.Bridge.UiBridgeDispatcher(vm, settingsMgr, stateMgr, sandbox);

            Logger.Current.Info("BehaviourE2E", "Diagnostic heartbeat entry");
            vm.LaunchSettings.DeveloperMode = true;

            string refreshRes = await bridge.HandleMessageAsync("""{"id":"l1","method":"system.logs.refresh"}""");
            refreshRes.Should().Contain("BehaviourE2E");
            vm.LaunchSettings.LiveLogText.Should().Contain("BehaviourE2E");

            await bridge.HandleMessageAsync("""{"id":"l2","method":"system.logs.clear"}""");
            vm.LaunchSettings.LiveLogText.Should().BeEmpty();

            await bridge.HandleMessageAsync("""{"id":"l3","method":"settings.patch","params":{"showLauncherTrayIcon":false,"useDiscordRichPresence":false}}""");
            vm.Settings.ShowLauncherTrayIcon.Should().BeFalse();
            vm.Settings.UseDiscordRichPresence.Should().BeFalse();
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F16")]
    public void F16_ChannelSettings_LocalePreviewAndResetDefaults_UpdatesEffectivePreview()
    {
        StaWpfRunner.Run(() =>
        {
            using var sandbox = new TestSandboxPaths();
            using var vm = CreateAuditedViewModel(sandbox);

            vm.LaunchSettings.Channel = "zcanary";
            vm.LaunchSettings.Locale = "ja-jp";
            vm.LaunchSettings.ForceRobloxLanguage = true;
            vm.LaunchSettings.EffectiveRobloxLocalePreview.Should().NotBeNullOrWhiteSpace();

            vm.LaunchSettings.ResetChannelDefaults();

            vm.LaunchSettings.Channel.Should().Be("production");
            vm.LaunchSettings.RobloxDomain.Should().Be("roblox.com");
        });
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F16")]
    public void F16_SettingsV2RoundTrip_AllM4UiAndCompanionPreferences_PersistCleanly()
    {
        using var sandbox = new TestSandboxPaths();
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Load();

        using (var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, settingsManager: settingsMgr))
        {
            vm.WindowIntegrations.CurrentPalette = ThemePalette.EmeraldTerminal;
            vm.WindowIntegrations.CurrentThemeMode = ThemeMode.Dark;
            vm.WindowIntegrations.UseAcrylicBackground = true;
            vm.WindowIntegrations.AcrylicBackgroundOpacity = 192;
            vm.WindowIntegrations.ReducedMotion = true;
            vm.Companion.ComplianceAcknowledged = true;
            vm.Companion.HudEnabled = true;
            vm.Companion.HudCorner = HudCorner.BottomLeft;
            vm.Companion.HudOpacity = 0.77;
            vm.SaveSettings(settingsMgr);
        }

        var reloaded = new SettingsStore(sandbox.SettingsFile);
        reloaded.Load();
        reloaded.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        reloaded.Prop.ThemePalette.Should().Be(ThemePalette.EmeraldTerminal);
        reloaded.Prop.ThemeMode.Should().Be(ThemeMode.Dark);
        reloaded.Prop.UseAcrylicBackground.Should().BeTrue();
        reloaded.Prop.AcrylicBackgroundOpacity.Should().Be(192);
        reloaded.Prop.ReducedMotion.Should().BeTrue();
        reloaded.Prop.Companion.ComplianceAcknowledged.Should().BeTrue();
        reloaded.Prop.Companion.HudEnabled.Should().BeTrue();
        reloaded.Prop.Companion.HudCorner.Should().Be(HudCorner.BottomLeft);
        reloaded.Prop.Companion.HudOpacity.Should().BeApproximately(0.77, 0.001);
    }

    // =========================================================================
    // Feature 17: R4 Compliant Overlays & Companion Workspace
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_ClickThroughExtendedStylesAndTelemetryRender()
    {
        StaWpfRunner.Run(() =>
        {
            using var target = new E2eNativeTestWindow("RobloxClient", 160, 120, 800, 600, visible: true);
            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);

            try
            {
                var settings = new CompanionSettings
                {
                    ComplianceAcknowledged = true,
                    HudEnabled = true,
                    HudOpacity = 0.80,
                    HudCorner = HudCorner.TopRight
                };
                var snapshot = new CompanionHudSnapshot(
                    1818,
                    "Natural Disaster Survival",
                    "job-f17",
                    "Tokyo · AP-East",
                    31,
                    TimeSpan.FromMinutes(15),
                    TimeSpan.FromMinutes(6),
                    "MainAcc",
                    IsAutoMuted: true,
                    IsEcoQoS: true,
                    Timers: [new SessionTimerEntry("t1", "Boss", true, TimeSpan.Zero, TimeSpan.FromSeconds(45), true)]);

                hud.Refresh(target.Hwnd, settings, snapshot);
                hud.IsVisible.Should().BeTrue();
                hud.Opacity.Should().BeApproximately(0.80, 0.001);
                hud.DisplayedLines.Should().Contain(l => l.Contains("Natural Disaster Survival", StringComparison.Ordinal));
                hud.DisplayedLines.Should().Contain(l => l.Contains("31 ms", StringComparison.Ordinal));

                nint hwnd = new WindowInteropHelper(hud).Handle;
                long exStyle = User32.GetWindowLongPtr(hwnd, User32.GWL_EXSTYLE).ToInt64();
                (exStyle & User32.WS_EX_TRANSPARENT).Should().Be(User32.WS_EX_TRANSPARENT);
                (exStyle & User32.WS_EX_NOACTIVATE).Should().Be(User32.WS_EX_NOACTIVATE);
                (exStyle & User32.WS_EX_TOOLWINDOW).Should().Be(User32.WS_EX_TOOLWINDOW);
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_FourCornerDockingAndTargetMoveTracking_TracksRelocation()
    {
        StaWpfRunner.Run(() =>
        {
            using var target = new E2eNativeTestWindow("RobloxClient", 100, 100, 720, 540, visible: true);
            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);

            try
            {
                var snapshot = new CompanionHudSnapshot(1818, "Crossroads", null, "SG", 22, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5), null, false, false, []);
                var corners = new[] { HudCorner.TopLeft, HudCorner.TopRight, HudCorner.BottomLeft, HudCorner.BottomRight };
                var positions = new List<(int X, int Y)>();

                foreach (var corner in corners)
                {
                    var settings = new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true, HudCorner = corner };
                    hud.Refresh(target.Hwnd, settings, snapshot);
                    positions.Add((hud.LastDockedX, hud.LastDockedY));
                }

                positions.Distinct().Should().HaveCount(4);

                int beforeX = hud.LastDockedX;
                int beforeY = hud.LastDockedY;
                User32.SetWindowPos(target.Hwnd, nint.Zero, 340, 260, 720, 540, 0x0014);
                hud.Refresh(target.Hwnd, new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true, HudCorner = HudCorner.BottomRight }, snapshot);

                hud.LastDockedX.Should().BeGreaterThan(beforeX);
                hud.LastDockedY.Should().BeGreaterThan(beforeY);
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_AutoHideRules_HidesOnDisabledUnconsentedOrZeroTarget()
    {
        StaWpfRunner.Run(() =>
        {
            using var target = new E2eNativeTestWindow("RobloxClient", 120, 120, 640, 480, visible: true);
            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);

            try
            {
                var snapshot = new CompanionHudSnapshot(1818, "Crossroads", null, "US", 40, TimeSpan.FromSeconds(10), TimeSpan.Zero, null, false, false, []);
                var settings = new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true };
                hud.Refresh(target.Hwnd, settings, snapshot);
                hud.IsVisible.Should().BeTrue();

                settings.HudEnabled = false;
                hud.Refresh(target.Hwnd, settings, snapshot);
                hud.IsVisible.Should().BeFalse();

                settings.HudEnabled = true;
                settings.ComplianceAcknowledged = false;
                hud.Refresh(target.Hwnd, settings, snapshot);
                hud.IsVisible.Should().BeFalse();

                settings.ComplianceAcknowledged = true;
                hud.Refresh(nint.Zero, settings, snapshot);
                hud.IsVisible.Should().BeFalse();
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CommandBarOverlayWindow_QuickActionsAndFocusRestoration_DispatchesAndRestoresTarget()
    {
        StaWpfRunner.Run(() =>
        {
            var fired = new List<string>();
            nint restored = nint.Zero;
            var fakeTarget = new nint(0xABCDEF);

            CommandBarActionCallbacks MakeCallbacks() => new()
            {
                QuickSwitcher = () => fired.Add("QuickSwitcher"),
                NextWindow = () => fired.Add("NextWindow"),
                TileGrid = () => fired.Add("TileGrid"),
                ToggleMute = h => fired.Add($"ToggleMute:{h}"),
                ToggleBorderless = h => fired.Add($"ToggleBorderless:{h}"),
                ToggleEcoQoS = h => fired.Add($"ToggleEcoQoS:{h}"),
                StartStopwatch = () => fired.Add("StartStopwatch"),
                ToggleHud = () => fired.Add("ToggleHud"),
                RestoreFocus = h =>
                {
                    restored = h;
                    return true;
                }
            };

            foreach (var (buttonName, expectsRestore) in new[]
            {
                ("QuickSwitcherButton", false),
                ("NextWindowButton", false),
                ("TileGridButton", true),
                ("ToggleMuteButton", true),
                ("ToggleBorderlessButton", true),
                ("ToggleEcoQoSButton", true),
                ("StartStopwatchButton", true),
                ("ToggleHudButton", true)
            })
            {
                restored = nint.Zero;
                var win = new CommandBarOverlayWindow(MakeCallbacks(), fakeTarget)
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
                    ((System.Windows.Controls.Button)win.FindName(buttonName)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    if (expectsRestore)
                        restored.Should().Be(fakeTarget);
                    else
                        restored.Should().Be(nint.Zero);
                }
                finally
                {
                    if (win.IsVisible) win.Close();
                }
            }

            fired.Should().HaveCount(8);
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public async Task F17_CompanionPage_TimersPlaceNotesServerBrowserAndHop_WiredEndToEnd()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            var settings = new Settings();
            var timerService = new SessionTimerService(notesDirectory: Path.Combine(sandbox.Base, "PlaceNotes"));
            var historyStore = new SessionHistoryStore(Path.Combine(sandbox.Base, "SessionHistory.json"));
            await historyStore.RecordSessionStartAsync(new SessionHistoryEntry
            {
                SessionId = "s-f17",
                PlaceId = 1818,
                GameName = "Crossroads",
                AccountUsername = "Tester"
            });

            var handler = new MockHttpMessageHandler();
            handler.WhenGet("games.roblox.com/v1/games/1818/servers/0").RespondWithJson(new
            {
                nextPageCursor = (string?)null,
                data = new[] { new { id = "srv-best", playing = 4, maxPlayers = 12, ping = 18, fps = 60.0 } }
            });
            using var roValra = new RoValraService(
                handler.ToHttpClient(),
                new StubPingProbe(18),
                Logger.Current,
                clientLatitude: null,
                clientLongitude: null,
                tcpRttProbe: (_, _, _, _) => Task.FromResult<int?>(18));

            using var vm = new MainWindowViewModel(
                settings,
                paths: sandbox,
                sessionTimerService: timerService,
                sessionHistoryStore: historyStore,
                roValraService: roValra,
                loadSynchronously: false);
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var bridge = new BaBaBooeyStrap.App.Bridge.UiBridgeDispatcher(vm, settingsMgr, stateMgr, sandbox);

            await bridge.HandleMessageAsync("""{"id":"1","method":"settings.patch","params":{"complianceAcknowledged":true}}""");
            settings.Companion.ComplianceAcknowledged.Should().BeTrue();

            await bridge.HandleMessageAsync("""{"id":"2","method":"companion.timers.startStopwatch","params":{"label":"E2E Run"}}""");
            vm.Companion.Timers.Should().ContainSingle(t => t.Label == "E2E Run");

            await bridge.HandleMessageAsync("""{"id":"3","method":"companion.notes.save","params":{"placeId":1818,"note":"Watch edges"}}""");
            vm.Companion.GetPlaceNote(1818).Should().Be("Watch edges");

            var servers = await vm.Companion.BrowsePublicServersAsync(1818);
            servers.Servers.Should().ContainSingle(s => s.Id == "srv-best");
            (await vm.Companion.FindLowestPingServerAsync(1818))!.ServerId.Should().Be("srv-best");
        });
    }

    // =========================================================================
    // Feature 18: CLI Entrypoints & Dispatch
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_MenuQuietAndNoLaunch_ResolvesExpectedStartupActions()
    {
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-menu"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ShowMenu);

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-quiet"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-quiet", "-nolaunch"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings([]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ShowMenu);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public async Task F18_CliDispatch_TestModeAndNoGpu_ParsesIsolationAndSoftwareRenderFlags()
    {
        using var sandbox = new TestSandboxPaths();
        var parsed = new LaunchSettings(["-testmode", "-nogpu", "-quiet"]);
        parsed.TestModeFlag.Active.Should().BeTrue();
        parsed.NoGPUFlag.Active.Should().BeTrue();
        parsed.QuietFlag.Active.Should().BeTrue();

        // TestMode prevents PreLaunchCleanupStep from deleting existing logs/versions
        string oldLog = Path.Combine(sandbox.Logs, "BaBaBooeyStrap_old.log");
        File.WriteAllText(oldLog, "keep me in testmode");
        File.SetLastWriteTimeUtc(oldLog, DateTime.UtcNow.AddDays(-60));

        var settings = new Settings { CleanerOptions = CleanerOptions.OneDay };
        var ctx = new BootstrapPipelineContext(parsed, settings, isStudio: false);
        var step = new PreLaunchCleanupStep(sandbox, Logger.Current);
        await step.ExecuteAsync(ctx);

        File.Exists(oldLog).Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_AccountAndPlaceIdAndJobId_ResolvesLaunchAccountAction()
    {
        var parsed = new LaunchSettings(["-account", "Alice", "-placeid", "1818", "-jobid", "job-999"]);
        parsed.AccountFlag.Active.Should().BeTrue();
        parsed.AccountFlag.Data.Should().Be("Alice");
        parsed.TargetFlag.Active.Should().BeTrue();
        parsed.TargetFlag.Data.Should().Be("1818");
        parsed.JobIdFlag.Active.Should().BeTrue();
        parsed.JobIdFlag.Data.Should().Be("job-999");

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(parsed)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.LaunchAccount);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_HoldNoHoldUpgradeAndBackgroundUpdater_ResolvesModes()
    {
        var holdMenu = new LaunchSettings(["-hold", "-menu"]);
        holdMenu.HoldFlag.Active.Should().BeTrue();
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(holdMenu)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.EnableHold);

        var noHoldPlay = new LaunchSettings(["-nohold", "roblox://experiences/start?placeId=1818"]);
        noHoldPlay.NoHoldFlag.Active.Should().BeTrue();
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(noHoldPlay)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.LaunchPlayer);

        var upgrade = new LaunchSettings(["-upgrade", "-menu"]);
        upgrade.UpgradeFlag.Active.Should().BeTrue();

        var bgUpdater = new LaunchSettings(["-backgroundupdater"]);
        bgUpdater.BackgroundUpdaterFlag.Active.Should().BeTrue();
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(bgUpdater)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.RunBackgroundUpdaterAndExit);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_BloxshadePruned_IgnoredAndAbsentFromLaunchSettingsContract()
    {
        typeof(LaunchSettings).GetProperties()
            .Should().NotContain(p => p.Name.Contains("Bloxshade", StringComparison.OrdinalIgnoreCase));

        var parsed = new LaunchSettings(["-bloxshade", "-quiet", "-nolaunch"]);
        parsed.QuietFlag.Active.Should().BeTrue();
        parsed.NoLaunchFlag.Active.Should().BeTrue();
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(parsed)
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);
    }

    // =========================================================================
    // Feature 19: win-x64 Publish Profile, Embedded Assets & Security Contract
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F19")]
    public void F19_PublishProfile_WinX64Xml_DeclaresSelfContainedSingleFileAndReadyToRun()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        string pubxmlPath = Path.Combine(repoRoot, "src", "BaBaBooeyStrap.App", "Properties", "PublishProfiles", "win-x64.pubxml");
        File.Exists(pubxmlPath).Should().BeTrue();

        var doc = XDocument.Load(pubxmlPath);
        string? GetProp(string name) => doc.Descendants(name).FirstOrDefault()?.Value;

        GetProp("TargetFramework").Should().Be("net8.0-windows");
        GetProp("RuntimeIdentifier").Should().Be("win-x64");
        GetProp("SelfContained").Should().Be("true");
        GetProp("PublishSingleFile").Should().Be("true");
        GetProp("IncludeNativeLibrariesForSelfExtract").Should().Be("true");
        GetProp("IncludeAllContentForSelfExtract").Should().Be("true");
        GetProp("PublishReadyToRun").Should().Be("true");
        GetProp("PublishTrimmed").Should().Be("false");
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F19")]
    public void F19_AppProjectAndManifest_ConfigurePerMonitorV2DpiAndHighDpiMode()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        string csprojPath = Path.Combine(repoRoot, "src", "BaBaBooeyStrap.App", "BaBaBooeyStrap.App.csproj");
        string manifestPath = Path.Combine(repoRoot, "src", "BaBaBooeyStrap.App", "Properties", "app.manifest");
        string appCsPath = Path.Combine(repoRoot, "src", "BaBaBooeyStrap.App", "App.xaml.cs");

        var csproj = XDocument.Load(csprojPath);
        csproj.Descendants("ApplicationHighDpiMode").FirstOrDefault()?.Value.Should().Be("PerMonitorV2");
        csproj.Descendants("PlatformTarget").FirstOrDefault()?.Value.Should().Be("x64");
        csproj.Descendants("UseWPF").FirstOrDefault()?.Value.Should().Be("true");

        string manifestXml = File.ReadAllText(manifestPath);
        manifestXml.Should().Contain("asInvoker");
        manifestXml.Should().NotContain("dpiAwareness", "PerMonitorV2 must be configured via ApplicationHighDpiMode to avoid WFAC010");

        string appCs = File.ReadAllText(appCsPath);
        appCs.Should().Contain("SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2)");
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F19")]
    public void F19_EmbeddedResources_LocalizationAndSoundPacks_LoadFromCompiledAssemblies()
    {
        var appAsm = typeof(LocalizationService).Assembly;
        var names = appAsm.GetManifestResourceNames();
        names.Should().Contain(n => n.EndsWith("en-US.json", StringComparison.OrdinalIgnoreCase));
        names.Should().Contain(n => n.EndsWith("zh-TW.json", StringComparison.OrdinalIgnoreCase));
        names.Should().Contain(n => n.EndsWith("DefaultFluent.xml", StringComparison.OrdinalIgnoreCase));

        foreach (var preset in new[] { SoundPackPreset.OldJump, SoundPackPreset.OldWalk, SoundPackPreset.OldGetUp, SoundPackPreset.Empty })
        {
            SoundPackResources.TryOpenPreview(preset, out Stream? stream).Should().BeTrue();
            using (stream)
            {
                stream!.Length.Should().BeGreaterThan(0);
            }
        }
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F19")]
    public void F19_ProductionAssemblies_VerifyWinX64PeHeadersAndZeroShadowRefs()
    {
        Assembly[] productionAssemblies =
        [
            typeof(Settings).Assembly,
            typeof(BaBaBooeyStrap.MultiInstance.WindowsMultiInstanceController).Assembly,
            typeof(BaBaBooeyStrap.Bootstrapper.Deployment.PackageExtractor).Assembly,
            typeof(BaBaBooeyStrap.Integrations.Window.WindowManipulationService).Assembly,
            typeof(BaBaBooeyStrap.App.App).Assembly
        ];

        foreach (var asm in productionAssemblies)
        {
            asm.ManifestModule.GetPEKind(out var peKinds, out var machine);
            machine.Should().Be(ImageFileMachine.AMD64);
            peKinds.HasFlag(PortableExecutableKinds.ILOnly).Should().BeTrue();
        }

        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        Directory.Exists(Path.Combine(repoRoot, "tests", "BaBaBooeyStrap.Tests", "Tier1_FeatureCoverage", "Engines"))
            .Should().BeFalse("dead shadow engines directory must remain retired");
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F19")]
    [Trait("Category", "SecurityBoundary")]
    public void F19_SecurityBoundary_AllProductionSources_ZeroProhibitedMemoryInjectionOrHookPrimitives()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Should().NotBeEmpty();

        var violations = new List<SecurityViolation>();
        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            violations.AddRange(StaticSecurityBoundaryScanner.ScanAllRules(file, source));
        }

        violations.Should().BeEmpty();
    }

    private sealed class StubPingProbe(int rttMs) : IPingProbe
    {
        public Task<int?> PingAsync(string ip, int timeoutMs, CancellationToken ct = default) =>
            Task.FromResult<int?>(rttMs);
    }
}
