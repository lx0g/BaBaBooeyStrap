using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.Deployment.Models;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F04")]
public sealed class Bootstrapper_PipelineResilienceAndPrefetchTests
{
    // =========================================================================
    // Feature #4: Pipeline Resilience (VersionCheck, CdnMirrorSelector, Downloader, DeploymentStep)
    // =========================================================================

    [Fact]
    public async Task F04_VersionCheckStep_RestrictedChannel401_403_404_RespectsChannelChangeModeAndCdnFallback()
    {
        using var sandbox = new TestSandboxPaths();
        const string prodGuid = "version-prod-fallback-1";

        var handler = new MockHttpMessageHandler();
        // Register production routes BEFORE /channel/* routes because MockHttpMessageHandler uses LastOrDefault(Contains)
        handler.WhenGet("https://clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithStatus(HttpStatusCode.InternalServerError);
        handler.WhenGet("https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.730.0.10", clientVersionUpload = prodGuid });

        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zrestricted403")
            .RespondWithStatus(HttpStatusCode.Forbidden);
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zrestricted401")
            .RespondWithStatus(HttpStatusCode.Unauthorized);
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zrestricted404")
            .RespondWithStatus(HttpStatusCode.NotFound);

        handler.WhenGet("https://setup.rbxcdn.com/versionStudio")
            .RespondWithString("version-012732894899482c");

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        // 1. ForceSwitch falls back to production & persists
        var forceSettings = new SettingsStore(sandbox.SettingsFile);
        forceSettings.Prop.Channel = "zrestricted403";
        forceSettings.Prop.ChannelChangeMode = ChannelChangeMode.ForceSwitch;
        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        var forceCtx = new BootstrapPipelineContext(new LaunchSettings(), forceSettings.Prop, isStudio: false);
        await new VersionCheckStep(sandbox, forceSettings, stateMgr, robloxStateMgr, client, Logger.Current, selector)
            .ExecuteAsync(forceCtx);

        forceCtx.FailureReason.Should().BeNull();
        forceCtx.Channel.Should().Be("production");
        forceCtx.ResolvedVersionGuid.Should().Be(prodGuid);
        forceSettings.Prop.Channel.Should().Be("production");

        // 2. Prompt decline sets IgnoreOutdatedChannel = true
        var promptSettings = new SettingsStore(Path.Combine(sandbox.Base, "settings_prompt.json"));
        promptSettings.Prop.Channel = "zrestricted401";
        promptSettings.Prop.ChannelChangeMode = ChannelChangeMode.Prompt;
        var promptState = new JsonManager<State>(Path.Combine(sandbox.Base, "state_prompt.json"));
        var promptCtx = new BootstrapPipelineContext(
            new LaunchSettings(),
            promptSettings.Prop,
            isStudio: false,
            channelChangePromptAsync: (req, _) =>
            {
                req.IsChannelRestrictedFallback.Should().BeTrue();
                return Task.FromResult(ChannelChangeDecision.KeepCurrentAndIgnore);
            });
        await new VersionCheckStep(sandbox, promptSettings, promptState, robloxStateMgr, client, Logger.Current, selector)
            .ExecuteAsync(promptCtx);

        promptCtx.FailureReason.Should().Contain("401");
        promptState.Prop.IgnoreOutdatedChannel.Should().BeTrue();

        // 3. Prompt accept switches to production
        promptState.Prop.IgnoreOutdatedChannel = false;
        var acceptCtx = new BootstrapPipelineContext(
            new LaunchSettings(),
            promptSettings.Prop,
            isStudio: false,
            channelChangePromptAsync: (_, _) => Task.FromResult(ChannelChangeDecision.SwitchToChannel));
        await new VersionCheckStep(sandbox, promptSettings, promptState, robloxStateMgr, client, Logger.Current, selector)
            .ExecuteAsync(acceptCtx);

        acceptCtx.FailureReason.Should().BeNull();
        acceptCtx.Channel.Should().Be("production");

        // 4. Ignore keeps channel and fails when no existing install
        var ignoreSettings = new SettingsStore(Path.Combine(sandbox.Base, "settings_ignore.json"));
        ignoreSettings.Prop.Channel = "zrestricted404";
        ignoreSettings.Prop.ChannelChangeMode = ChannelChangeMode.Ignore;
        var ignoreCtx = new BootstrapPipelineContext(new LaunchSettings(), ignoreSettings.Prop, isStudio: false);
        await new VersionCheckStep(sandbox, ignoreSettings, stateMgr, robloxStateMgr, client, Logger.Current, selector)
            .ExecuteAsync(ignoreCtx);

        ignoreCtx.FailureReason.Should().Contain("Ignore");
        ignoreCtx.RequiresDownload.Should().BeFalse();
    }

    [Fact]
    public async Task F04_CdnMirrorSelector_Probing_VersionStudioFallbackToVersion_AndRttRanking()
    {
        var handler = new MockHttpMessageHandler();

        // setup.rbxcdn.com: /versionStudio returns 200 text/html soft-404, /version returns valid version-* after delay
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio")
            .RespondWithString("<html>Not Found</html>", "text/html", HttpStatusCode.OK);
        handler.WhenGet("https://setup.rbxcdn.com/version")
            .RespondWith(async (_, ct) =>
            {
                await Task.Delay(80, ct);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("version-slow-fallback", Encoding.UTF8, "text/plain")
                };
            });

        // setup-cf.rbxcdn.com: /versionStudio returns 404, /version returns valid version-* fast
        handler.WhenGet("https://setup-cf.rbxcdn.com/versionStudio")
            .RespondWithStatus(HttpStatusCode.NotFound);
        handler.WhenGet("https://setup-cf.rbxcdn.com/version")
            .RespondWithString("version-fast-cf");

        // Others unavailable
        handler.WhenGet("https://setup-ak.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://setup-aws.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://s3.amazonaws.com/setup.roblox.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        IReadOnlyList<string> ordered = await selector.ResolveOrderedCdnUrlsAsync(forceRefresh: true);

        ordered.Should().HaveCount(CdnMirrorSelectorDefaults.GlobalMirrors.Count);
        ordered[0].Should().Be("https://setup-cf.rbxcdn.com");
        ordered.Should().Contain(CdnMirrorSelectorDefaults.GlobalMirrors);
    }

    [Fact]
    public async Task F04_PackageDownloader_MultiMirrorRotation_RecoversFrom403_404AndMd5Mismatch()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-mirror-rotation";
        byte[] validZip = MockRobloxEnvironment.CreateZipBytes(new Dictionary<string, byte[]>
        {
            ["RobloxPlayerBeta.exe"] = [0x4D, 0x5A, 0x11, 0x22]
        });
        string validMd5 = Convert.ToHexString(MD5.HashData(validZip)).ToLowerInvariant();

        var handler = new MockHttpMessageHandler();
        int pkg1Attempts = 0;
        handler.WhenGet($"https://m1.rbxcdn.com/{versionGuid}-RobloxApp.zip")
            .RespondWith((_, _) =>
            {
                Interlocked.Increment(ref pkg1Attempts);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            });
        handler.WhenGet($"https://m2.rbxcdn.com/{versionGuid}-RobloxApp.zip")
            .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Encoding.UTF8.GetBytes("corrupt-bytes"))
            }));
        handler.WhenGet($"https://m3.rbxcdn.com/{versionGuid}-RobloxApp.zip")
            .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(validZip)
            }));

        using var client = handler.ToHttpClient();
        var downloader = new PackageDownloader();
        var progressValues = new List<double>();
        var progress = new SyncProgress<PackageDownloadProgress>(p =>
        {
            lock (progressValues) progressValues.Add(p.ProgressPercentage);
        });

        var records = new[] { new PackageRecord("RobloxApp.zip", validMd5, validZip.Length, validZip.Length) };
        var files = await downloader.DownloadPackagesWithFallbackAsync(
            client,
            ["https://m1.rbxcdn.com", "https://m2.rbxcdn.com", "https://m3.rbxcdn.com"],
            versionGuid,
            records,
            Path.Combine(sandbox.Downloads, versionGuid),
            progress);

        files.Should().ContainSingle();
        File.ReadAllBytes(files[0]).Should().Equal(validZip);
        pkg1Attempts.Should().BeGreaterThanOrEqualTo(1);
        progressValues.Should().NotBeEmpty();
        progressValues[^1].Should().Be(100.0);
    }

    [Fact]
    public async Task F04_PackageDeploymentStep_AtomicStagingAndRootPrefixExtraction_DeploysAndSwaps()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-atomic-swap-e2e";
        string targetDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string oldSentinel = Path.Combine(targetDir, "old_version_file.txt");
        await File.WriteAllTextAsync(oldSentinel, "stale");

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current);

        var context = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            LatestVersion = "0.731.0.5",
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        await step.ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        File.Exists(oldSentinel).Should().BeFalse("atomic directory swap must replace previous contents");
        File.Exists(Path.Combine(targetDir, "RobloxPlayerBeta.exe")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "WebView2Loader.dll")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "ssl", "cacert.pem")).Should().BeTrue();
        File.Exists(Path.Combine(targetDir, "AppSettings.xml")).Should().BeTrue();
        robloxStateMgr.Prop.Player.VersionGuid.Should().Be(versionGuid);
        Directory.GetDirectories(sandbox.Versions, "*.staging_*").Should().BeEmpty();
        Directory.GetDirectories(sandbox.Versions, "*.backup_*").Should().BeEmpty();
    }

    [Fact]
    public async Task F04_VersionInstallationValidator_TryRepairFromCachedDownloadsAsync_RepairsIncompleteVersion()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-cached-repair-e2e";

        var (handler, packages) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current);

        var initialCtx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ResolvedVersionGuid = versionGuid,
            LatestVersion = "0.731.0.5",
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };
        await step.ExecuteAsync(initialCtx);
        initialCtx.FailureReason.Should().BeNull();

        string versionDir = sandbox.GetVersionDirectory(versionGuid);
        string webViewDll = Path.Combine(versionDir, "WebView2Loader.dll");
        string cacertPem = Path.Combine(versionDir, "ssl", "cacert.pem");

        // Ensure cached zips exist in Downloads/{versionGuid}
        File.Exists(Path.Combine(sandbox.Downloads, versionGuid, "WebView2.zip")).Should().BeTrue();
        File.Exists(Path.Combine(sandbox.Downloads, versionGuid, "ssl.zip")).Should().BeTrue();

        File.Delete(webViewDll);
        File.Delete(cacertPem);

        var repairCtx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            RequiresDownload = false
        };

        await step.ExecuteAsync(repairCtx);

        repairCtx.FailureReason.Should().BeNull();
        File.Exists(webViewDll).Should().BeTrue();
        File.Exists(cacertPem).Should().BeTrue();
        packages.Should().NotBeEmpty();
    }

    // =========================================================================
    // Feature #5: BackgroundPrefetchService & LaunchSettings / TestMode
    // =========================================================================

    [Fact]
    [Trait("Feature", "F05")]
    public void F05_LaunchSettings_ParsesAllV2CliFlags_IncludingNoHoldAndBackgroundUpdater()
    {
        var full = new LaunchSettings([
            "-testmode", "-nogpu", "-upgrade", "-backgroundupdater",
            "-nohold", "-account", "MainAcc", "-target", "1818", "-jobid", "job-99", "-detach"
        ]);

        full.TestModeFlag.Active.Should().BeTrue();
        full.NoGPUFlag.Active.Should().BeTrue();
        full.UpgradeFlag.Active.Should().BeTrue();
        full.BackgroundUpdaterFlag.Active.Should().BeTrue();
        full.NoHoldFlag.Active.Should().BeTrue();
        full.AccountFlag.Active.Should().BeTrue();
        full.AccountFlag.Data.Should().Be("MainAcc");
        full.TargetFlag.Active.Should().BeTrue();
        full.TargetFlag.Data.Should().Be("1818");
        full.JobIdFlag.Active.Should().BeTrue();
        full.JobIdFlag.Data.Should().Be("job-99");
        full.DetachFlag.Active.Should().BeTrue();

        var alias = new LaunchSettings(["-no-hold"]);
        alias.NoHoldFlag.Active.Should().BeTrue();

        var protocolClearsPrivileged = new LaunchSettings([
            "-install", "-uninstall", "-watcher", "-player", "roblox-player:1+launchmode:play"
        ]);
        protocolClearsPrivileged.RobloxLaunchMode.Should().Be(LaunchMode.Player);
        protocolClearsPrivileged.InstallFlag.Active.Should().BeFalse();
        protocolClearsPrivileged.UninstallFlag.Active.Should().BeFalse();
        protocolClearsPrivileged.WatcherFlag.Active.Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_WhenEnabled_PrefetchesPlayerPackagesIntoDownloadsOnly()
    {
        using var sandbox = new TestSandboxPaths();
        const string latestGuid = "version-prefetch-e2e-1";

        byte[] appZip = BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]));
        byte[] studioZip = BuildZip(("RobloxStudioBeta.exe", [0x4D, 0x5A]));
        string manifest = BuildManifest(("RobloxApp.zip", appZip), ("RobloxStudio.zip", studioZip));

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.731.0.9", clientVersionUpload = latestGuid });
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio").RespondWithString("version-012732894899482c");
        handler.WhenGet($"https://setup.rbxcdn.com/{latestGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"https://setup.rbxcdn.com/{latestGuid}-RobloxApp.zip").RespondWithBytes(appZip);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using var prefetch = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        var result = await prefetch.PrefetchOnceAsync();

        result.Status.Should().Be(PrefetchStatus.Prefetched);
        result.VersionGuid.Should().Be(latestGuid);
        result.PackageCount.Should().Be(1, "StudioOnlyPackages must be excluded from player prefetch");

        File.Exists(Path.Combine(sandbox.Downloads, latestGuid, "RobloxApp.zip")).Should().BeTrue();
        File.Exists(Path.Combine(sandbox.Downloads, latestGuid, "RobloxStudio.zip")).Should().BeFalse();
        Directory.Exists(sandbox.GetVersionDirectory(latestGuid)).Should().BeFalse();
        File.Exists(sandbox.RobloxStateFile).Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_IgnoreSettingsToggle_ForcesPrefetchForCliBackgroundUpdater()
    {
        using var sandbox = new TestSandboxPaths();
        const string latestGuid = "version-prefetch-forced";

        byte[] appZip = BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]));
        string manifest = BuildManifest(("RobloxApp.zip", appZip));

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.731.0.9", clientVersionUpload = latestGuid });
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio").RespondWithString("version-012732894899482c");
        handler.WhenGet($"https://setup.rbxcdn.com/{latestGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"https://setup.rbxcdn.com/{latestGuid}-RobloxApp.zip").RespondWithBytes(appZip);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = false;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using var prefetch = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        var result = await prefetch.PrefetchOnceAsync(ignoreSettingsToggle: true);

        result.Status.Should().Be(PrefetchStatus.Prefetched);
        result.VersionGuid.Should().Be(latestGuid);
        File.Exists(Path.Combine(sandbox.Downloads, latestGuid, "RobloxApp.zip")).Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_TestModePipeline_EndToEnd_StagesWithoutMutatingVersionsStateOrCleaner()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-testmode-full-e2e";

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/ztest")
            .RespondWithJson(new { version = "0.732.0.1", clientVersionUpload = versionGuid });
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio").RespondWithString("version-012732894899482c");

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.Channel = "production";
        settingsMgr.Prop.ChannelChangeMode = ChannelChangeMode.ForceSwitch;
        settingsMgr.Prop.CleanerOptions = CleanerOptions.OneDay;
        settingsMgr.Prop.CleanerDirectories = ["BaBaBooeyStrapLogs"];
        settingsMgr.Save();

        string staleLog = Path.Combine(sandbox.Logs, "testmode_keep.log");
        await File.WriteAllTextAsync(staleLog, "old log");
        File.SetLastWriteTimeUtc(staleLog, DateTime.UtcNow.AddDays(-10));

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var context = new BootstrapPipelineContext(new LaunchSettings(["-testmode", "-channel", "ztest"]), settingsMgr.Prop, isStudio: false);

        await new VersionCheckStep(sandbox, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, selector)
            .ExecuteAsync(context);
        await new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current)
            .ExecuteAsync(context);
        await new PreLaunchCleanupStep(sandbox, Logger.Current)
            .ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        settingsMgr.Prop.Channel.Should().Be("production", "TestMode must not persist channel changes");
        Directory.Exists(sandbox.GetVersionDirectory(versionGuid)).Should().BeFalse("TestMode must not create Versions/{guid}");
        File.Exists(sandbox.RobloxStateFile).Should().BeFalse("TestMode must not create RobloxState.json");
        File.Exists(staleLog).Should().BeTrue("TestMode must skip PreLaunchCleanup");
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_StartIdlePrefetch_HonorsActiveLaunchGuard()
    {
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        var guardInvoked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var prefetch = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);

        prefetch.StartIdlePrefetch(
            initialDelay: TimeSpan.FromMilliseconds(20),
            isLaunchActive: () =>
            {
                guardInvoked.TrySetResult(true);
                return true;
            });

        (await guardInvoked.Task.WaitAsync(TimeSpan.FromSeconds(5))).Should().BeTrue();
        await Task.Delay(50);
        handler.RecordedRequests.Should().BeEmpty("active launch guard must suppress background network requests");
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private static (MockHttpMessageHandler Handler, IReadOnlyList<(string Name, byte[] Bytes)> Packages) CreateCompletePlayerServer(
        string cdnBase,
        string versionGuid)
    {
        var pkgs = new List<(string Name, byte[] Bytes)>
        {
            ("RobloxApp.zip", BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]))),
            ("WebView2.zip", BuildZip(("WebView2Loader.dll", [0x4D, 0x5A]))),
            ("ssl.zip", BuildZip(("cacert.pem", Encoding.UTF8.GetBytes("cert")))),
            ("content-textures3.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-terrain.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-platform-fonts.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-configs.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-fonts.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-sky.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-sounds.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("content-textures2.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("extracontent-luapackages.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("extracontent-translations.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok")))),
            ("shaders.zip", BuildZip(("placeholder.txt", Encoding.UTF8.GetBytes("ok"))))
        };

        var manifestSb = new StringBuilder("v0\n");
        var handler = new MockHttpMessageHandler();
        foreach (var (name, bytes) in pkgs)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            manifestSb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
            byte[] captured = bytes;
            handler.WhenGet($"{cdnBase}/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
            handler.WhenGet($"{cdnBase}/channel/ztest/{versionGuid}-{name}")
                .RespondWith((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(captured) }));
        }

        string manifest = manifestSb.ToString();
        handler.WhenGet($"{cdnBase}/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"{cdnBase}/channel/ztest/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);

        return (handler, pkgs);
    }

    private static string BuildManifest(params (string Name, byte[] Bytes)[] packages)
    {
        var sb = new StringBuilder("v0\n");
        foreach (var (name, bytes) in packages)
        {
            string md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
            sb.Append(name).Append('\n').Append(md5).Append('\n').Append(bytes.Length).Append('\n').Append(bytes.Length).Append('\n');
        }
        return sb.ToString();
    }

    private static byte[] BuildZip(params (string EntryName, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (entryName, content) in entries)
            {
                var entry = archive.CreateEntry(entryName);
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }
        return ms.ToArray();
    }
}
