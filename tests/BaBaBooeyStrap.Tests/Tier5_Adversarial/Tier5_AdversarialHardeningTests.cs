using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Mods;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier5_Adversarial;

[Trait("Tier", "Tier5")]
[Collection("LocalizationSingleton")]
public sealed class Tier5_AdversarialHardeningTests : IDisposable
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
    public async Task MainWindowViewModel_InitializeAsync_DoesNotCrash_WhenSettingsContainsMissingEnabledModPack()
    {
        using var sandbox = new TestSandboxPaths();
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Load();
        settingsMgr.Prop.ModPacks.Add(new ModPackConfig
        {
            Id = "deleted-or-imported-pack",
            Name = "Missing Pack",
            Priority = 0,
            Enabled = true
        });
        settingsMgr.Save();

        using var vm = new MainWindowViewModel(
            settingsMgr.Prop,
            paths: sandbox,
            settingsManager: settingsMgr,
            loadSynchronously: false);

        Func<Task> act = () => vm.InitializeAsync();
        await act.Should().NotThrowAsync("missing enabled mod pack on disk must not abort Studio/MainWindow initialization");
    }

    [Fact]
    public async Task StudioViewModel_InitializeAsync_DetectsConflictsBetweenValidPacks_WhenMissingEnabledPackAlsoExists()
    {
        using var sandbox = new TestSandboxPaths();
        string pack1Dir = Path.Combine(sandbox.Base, "ModPacks", "pack-one", "content", "textures");
        string pack2Dir = Path.Combine(sandbox.Base, "ModPacks", "pack-two", "content", "textures");
        Directory.CreateDirectory(pack1Dir);
        Directory.CreateDirectory(pack2Dir);
        await File.WriteAllBytesAsync(Path.Combine(pack1Dir, "sky.png"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(pack2Dir, "sky.png"), [4, 5, 6]);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Load();
        settingsMgr.Prop.ModPacks.AddRange([
            new ModPackConfig { Id = "pack-one", Name = "Pack One", Priority = 0, Enabled = true },
            new ModPackConfig { Id = "missing-pack", Name = "Missing Pack", Priority = 1, Enabled = true },
            new ModPackConfig { Id = "pack-two", Name = "Pack Two", Priority = 2, Enabled = true }
        ]);
        settingsMgr.Save();

        using var vm = new MainWindowViewModel(
            settingsMgr.Prop,
            paths: sandbox,
            settingsManager: settingsMgr,
            loadSynchronously: false);

        await vm.InitializeAsync();

        vm.Studio.ModConflicts.Should().ContainSingle(c =>
            c.RelativePath == "content/textures/sky.png" &&
            c.WinningPackId == "pack-two" &&
            c.ShadowedPackIds.Contains("pack-one"));
    }

    [Theory]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 720, 520, 1.0)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 720, 520, 1.25)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 720, 520, 1.5)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 1200, 780, 1.0)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 1200, 780, 1.25)]
    [InlineData(AppLanguage.English, LocalizationService.EnglishTag, 1200, 780, 1.5)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720, 520, 1.0)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720, 520, 1.25)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 720, 520, 1.5)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 1200, 780, 1.0)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 1200, 780, 1.25)]
    [InlineData(AppLanguage.TraditionalChinese, LocalizationService.TraditionalChineseTag, 1200, 780, 1.5)]
    public async Task HostedMainWindow_AllWorkspacesAndSubPages_PassLayoutAudit(
        AppLanguage language,
        string languageTag,
        double width,
        double height,
        double dpiScale)
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            LocalizationService.Instance.ApplyLanguage(language);
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new SettingsStore(sandbox.SettingsFile);
            settingsMgr.Load();
            settingsMgr.Prop.ReducedMotion = true;
            settingsMgr.Prop.DeveloperMode = true;

            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
            var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
            accountStore.Upsert(new RobloxAccount
            {
                Id = Guid.NewGuid(),
                Username = "Tier5Player",
                DisplayName = "Tier 5 Player",
                UserId = 5555,
                Cookie = "dummy",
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
                Width = width / dpiScale,
                Height = height / dpiScale,
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };
            AttachSharedResources(window, languageTag);

            try
            {
                window.Show();
                await vm.InitializeAsync();
                StaWpfRunner.PumpDispatcher(System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                void AuditCurrent(string step)
                {
                    var rootContent = (FrameworkElement)window.Content;
                    rootContent.DataContext = vm;
                    window.Content = null;
                    try
                    {
                        AttachSharedResources(rootContent, languageTag);
                        ThemeService.ApplyWorkspacePalette(rootContent.Resources, vm.WindowIntegrations.CurrentPalette, false, 255);
                        var res = WpfLayoutAuditor.Audit(rootContent, width, height, dpiScale);
                        res.IsValid.Should().BeTrue(
                            $"MainWindow {step} @ {width}x{height} ({dpiScale:0.##}x, {languageTag}) failed: " +
                            string.Join(" | ", res.Violations.Select(v => $"[{v.Category}] {v.ElementDescription}: {v.Message}")));
                    }
                    finally
                    {
                        rootContent.LayoutTransform = Transform.Identity;
                        window.Content = rootContent;
                    }
                }

                // Rapid UiStyle + Palette + Bridge stress across all 3 skins and dark/light modes
                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    foreach (var palette in Enum.GetValues<ThemePalette>())
                    {
                        string patchRes = await window.Bridge.HandleMessageAsync(System.Text.Json.JsonSerializer.Serialize(new
                        {
                            id = $"stress-{skin}-{palette}",
                            method = "settings.patch",
                            @params = new { uiStyle = skin.ToString(), themePalette = palette.ToString() }
                        }));
                        patchRes.Should().Contain("\"ok\":true");
                    }
                    StaWpfRunner.PumpDispatcher(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    AuditCurrent($"Skin:{skin}");
                }
            }
            finally
            {
                window.ForceClose();
            }
        });
    }

    [Fact]
    public async Task SettingsStore_RecoversGracefully_FromCorruptTruncatedAndNonObjectPayloads_AndConcurrentStorm()
    {
        using var sandbox = new TestSandboxPaths();
        string[] badPayloads =
        [
            "",
            "   \r\n  ",
            "{ \"SettingsVersion\": 2, \"ThemePalette\": ",
            "[1, 2, 3]",
            "null",
            "12345",
            "{\"SettingsVersion\": 1, \"Theme\": 999, \"ChannelChangeMode\": \"bogus\", \"UnknownObj\": {\"a\":[1,2,3]}}"
        ];

        for (int i = 0; i < badPayloads.Length; i++)
        {
            string p = Path.Combine(sandbox.Base, $"bad_{i}.json");
            File.WriteAllText(p, badPayloads[i], Encoding.UTF8);
            var store = new SettingsStore(p);
            store.Load(alertFailure: false);
            store.Prop.SettingsVersion.Should().Be(2);
            store.Prop.Companion.Should().NotBeNull();
            store.Prop.ExperienceProfiles.Should().NotBeNull();
            store.Prop.ModPacks.Should().NotBeNull();
        }

        string concurrentPath = Path.Combine(sandbox.Base, "concurrent.json");
        var seed = new SettingsStore(concurrentPath);
        seed.Load();
        seed.Save();

        var tasks = Enumerable.Range(0, 12).Select(idx => Task.Run(async () =>
        {
            for (int r = 0; r < 4; r++)
            {
                var s = new SettingsStore(concurrentPath);
                await s.LoadAsync(alertFailure: false);
                var palettes = Enum.GetValues<ThemePalette>();
                s.Prop.ThemePalette = palettes[(idx + r) % palettes.Length];
                await s.SaveAsync();
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        var finalStore = new SettingsStore(concurrentPath);
        finalStore.Load(alertFailure: true);
        finalStore.Prop.SettingsVersion.Should().Be(2);
    }

    [Fact]
    public async Task LaunchCoordinator_And_GlobalSettingsGuard_SurviveConcurrentLockOrderAndDisposeUnderQueue()
    {
        using var sandbox = new TestSandboxPaths();
        string gsPath = Path.Combine(sandbox.Base, "GlobalBasicSettings_13.xml");
        File.WriteAllText(gsPath, "<roblox><Item class=\"UserGameSettings\"><Properties><float name=\"MouseSensitivity\">0.5</float></Properties></Item></roblox>");
        var gsMgr = new GlobalSettingsManager(gsPath);
        using var guard = new GlobalSettingsGuard(gsMgr, sandbox.Base, () => Array.Empty<int>());

        int active = 0;
        int maxActive = 0;
        using var coord = new LaunchCoordinator(async (req, ct) =>
        {
            int cur = Interlocked.Increment(ref active);
            int prev;
            do { prev = maxActive; } while (cur > prev && Interlocked.CompareExchange(ref maxActive, cur, prev) != prev);

            await using var scope = await guard.BeginLaunchSessionAsync(ct);
            guard.ApplyProfileForLaunch(new RobloxClientSettingsProfile { MasterVolumePercent = 25 });
            await Task.Delay(5, ct);
            guard.RestoreOriginalAndProtect(Array.Empty<int>(), enableReadOnlyProtection: false);

            Interlocked.Decrement(ref active);
            return new LaunchExecutionResult(true, null, 1000, null);
        });

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            coord.LaunchAsync(new LaunchRequest(LaunchSettings: new LaunchSettings(i % 2 == 0 ? ["-nohold"] : ["-menu"])))));
        maxActive.Should().Be(1);
        results.Should().OnlyContain(r => r.Success);

        // DisposeAsync while launches are queued
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var coord2 = new LaunchCoordinator(async (_, _) =>
        {
            entered.Set();
            await Task.Run(() => release.Wait(TimeSpan.FromSeconds(5)));
            return new LaunchExecutionResult(true, null, 1, null);
        });

        var first = coord2.LaunchAsync(new LaunchRequest());
        entered.Wait(TimeSpan.FromSeconds(5));
        var queued = Enumerable.Range(0, 3).Select(_ => coord2.LaunchAsync(new LaunchRequest())).ToArray();
        await Task.Delay(30);
        await coord2.DisposeAsync();
        release.Set();
        await first;

        foreach (var q in queued)
        {
            Func<Task> waitQueued = () => q;
            await waitQueued.Should().ThrowAsync<ObjectDisposedException>();
        }
    }

    [Fact]
    public async Task FastFlagManager_And_ModPackService_EnforceTypedJsonAtomicityAndPathTraversalGuards()
    {
        using var sandbox = new TestSandboxPaths();
        string ffPath = Path.Combine(sandbox.Base, "ClientAppSettings.json");
        var ff = new FastFlagManager(ffPath);
        ff.SetFlag("FFlagKeepMe", true);
        ff.Save();

        ff.ImportJson("// comment\n{\n  \"FFlagKeepMe\": true,\n  \"FIntLarge\": 9007199254740993,\n}");
        ff.Save();

        Action badImport = () => ff.ImportJson("{ invalid");
        badImport.Should().Throw<JsonException>();
        ff.GetFlag("FFlagKeepMe").Should().Be(true);
        ff.GetFlag("FIntLarge").Should().Be(9007199254740993L);

        File.WriteAllText(ffPath, "{ truncated");
        ff.Load();
        File.ReadAllText(ffPath).Trim().Should().Be("{}");

        string packsDir = Path.Combine(sandbox.Base, "ModPacks");
        string overlayDir = Path.Combine(sandbox.Base, "Overlay");
        string packA = Path.Combine(packsDir, "pack-a");
        Directory.CreateDirectory(Path.Combine(packA, "content", "textures"));
        File.WriteAllBytes(Path.Combine(packA, "content", "textures", "a.png"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(packA, "payload.dll"), [0x4D, 0x5A]);

        var svc = new ModPackService(packsDir, overlayDir);
        var discovered = await svc.DiscoverPacksAsync();
        discovered.Should().ContainSingle();
        discovered[0].RelativeFiles.Should().NotContain(r => r.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

        Func<Task> traversal = () => svc.ApplyOrderedPacksAsync(
            [new ModPackConfig { Id = "..\\..\\Outside", Enabled = true }],
            Array.Empty<int>());
        await traversal.Should().ThrowAsync<DirectoryNotFoundException>();
    }
}
