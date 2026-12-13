using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Bootstrapper.Deployment.Models;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F01")]
public sealed class M1_V2CoreAndPipeline_BoundaryTests
{
    // =========================================================================
    // Feature #1 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    public void F01_SettingsMigration_NumericStringLegacyValues_Maps0123AndLeavesInvalidSafe()
    {
        var map = new (string Theme, string Mode, ThemeMode ExpectedTheme, ChannelChangeMode ExpectedMode)[]
        {
            ("0", "0", ThemeMode.System, ChannelChangeMode.ForceSwitch),
            ("1", "1", ThemeMode.Light, ChannelChangeMode.Prompt),
            ("2", "2", ThemeMode.Dark, ChannelChangeMode.Ignore),
            ("1", "3", ThemeMode.Light, ChannelChangeMode.ForceSwitch)
        };

        foreach (var (theme, mode, expectedTheme, expectedMode) in map)
        {
            var target = new Settings();
            SettingsMigration.MigrateFromJson($$"""{"Theme":"{{theme}}","ChannelChangeMode":"{{mode}}"}""", target);
            target.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
            target.ThemeMode.Should().Be(expectedTheme);
            target.ChannelChangeMode.Should().Be(expectedMode);
        }

        var invalidTarget = new Settings();
        SettingsMigration.MigrateFromJson("""{"Theme":"NotATemplate","ChannelChangeMode":"99"}""", invalidTarget);
        invalidTarget.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        invalidTarget.ThemeMode.Should().Be(ThemeMode.System);
        invalidTarget.ChannelChangeMode.Should().Be(ChannelChangeMode.ForceSwitch);
    }

    [Fact]
    public void F01_ProfileTransferService_InvalidSchemaVersion_ZeroOrThree_ThrowsInvalidDataException()
    {
        using var sandbox = new TestSandboxPaths();
        foreach (int badVersion in new[] { 0, 3 })
        {
            string path = Path.Combine(sandbox.Base, $"bundle_v{badVersion}.json");
            File.WriteAllText(path, $$"""{"SchemaVersion":{{badVersion}},"Settings":{"SettingsVersion":2} }""");

            Action act = () => ProfileTransferService.ImportFromFile(path);
            act.Should().Throw<InvalidDataException>().WithMessage("*schema version*");
        }
    }

    [Fact]
    public void F01_ProfileTransferService_OversizedFileOver5MB_RejectsBeforeParsing()
    {
        using var sandbox = new TestSandboxPaths();
        string path = Path.Combine(sandbox.Base, "oversized_bundle.json");
        using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.SetLength(ProfileTransferService.MaxImportFileBytes + 1);
        }

        Action act = () => ProfileTransferService.ImportFromFile(path);
        act.Should().Throw<InvalidDataException>().WithMessage("*maximum allowed size*");
    }

    [Fact]
    public void F01_ProfileTransferService_UntrustedRobloxDomainAndMissingSettings_SanitizedOrRejected()
    {
        using var sandbox = new TestSandboxPaths();

        string missingSettingsPath = Path.Combine(sandbox.Base, "missing_settings.json");
        File.WriteAllText(missingSettingsPath, """{"SchemaVersion":2,"Settings":null}""");
        Action missingAct = () => ProfileTransferService.ImportFromFile(missingSettingsPath);
        missingAct.Should().Throw<InvalidDataException>().WithMessage("*missing settings*");

        string spoofingPath = Path.Combine(sandbox.Base, "spoofed_domain.json");
        File.WriteAllText(spoofingPath, """{"SchemaVersion":2,"Settings":{"SettingsVersion":2,"RobloxDomain":"roblox.com.attacker.tld"}}""");
        ProfileTransferService.ImportFromFile(spoofingPath).Settings.RobloxDomain.Should().Be("roblox.com");

        string validSubdomainPath = Path.Combine(sandbox.Base, "valid_subdomain.json");
        File.WriteAllText(validSubdomainPath, """{"SchemaVersion":2,"Settings":{"SettingsVersion":2,"RobloxDomain":"clientsettings.roblox.com"}}""");
        ProfileTransferService.ImportFromFile(validSubdomainPath).Settings.RobloxDomain.Should().Be("clientsettings.roblox.com");
    }

    [Fact]
    public void F01_ExperienceProfile_JsonElementNormalization_PreservesInt64Boundary2Pow53Plus1()
    {
        using var sandbox = new TestSandboxPaths();
        const long boundaryInt64 = 9007199254740993L; // 2^53 + 1

        var store = new SettingsStore(sandbox.SettingsFile);
        store.Prop.ExperienceProfiles.Add(new ExperienceProfile
        {
            Id = "exp-boundary",
            Name = "Int64Boundary",
            FastFlagOverrides = new Dictionary<string, object>
            {
                ["DFIntPrecise"] = boundaryInt64,
                ["FNumFloat"] = 3.25
            }
        });
        store.Save();

        var reloaded = new SettingsStore(sandbox.SettingsFile);
        reloaded.Load(alertFailure: false);
        reloaded.Prop.ExperienceProfiles.Should().ContainSingle();
        reloaded.Prop.ExperienceProfiles[0].FastFlagOverrides["DFIntPrecise"].Should().Be(boundaryInt64);
        reloaded.Prop.ExperienceProfiles[0].FastFlagOverrides["FNumFloat"].Should().Be(3.25);

        string exportPath = Path.Combine(sandbox.Base, "bundle_int64.json");
        var ffManager = new FastFlagManager(sandbox.GetClientSettingsPath());
        var joinStore = new JoinTargetStore(sandbox.TargetsFile);
        ProfileTransferService.ExportToFile(exportPath, reloaded.Prop, ffManager, joinStore);

        var imported = ProfileTransferService.ImportFromFile(exportPath);
        imported.Settings.ExperienceProfiles[0].FastFlagOverrides["DFIntPrecise"].Should().Be(boundaryInt64);
        imported.Settings.ExperienceProfiles[0].FastFlagOverrides["FNumFloat"].Should().Be(3.25);
    }

    // =========================================================================
    // Feature #2 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F02")]
    public void F02_AppHttpClientFactory_DisposedFactory_ThrowsObjectDisposedException()
    {
        var factory = new AppHttpClientFactory();
        factory.Dispose();

        Action createAfterDispose = () => factory.CreateClient(AppHttpClientNames.Default);
        createAfterDispose.Should().Throw<ObjectDisposedException>();

        // Shared singleton Dispose() must be a safe no-op
        AppHttpClientFactory.Shared.Dispose();
        using var sharedClient = AppHttpClientFactory.Shared.CreateClient(AppHttpClientNames.Probe);
        sharedClient.Timeout.Should().Be(TimeSpan.FromSeconds(5));
    }

    [Fact]
    [Trait("Feature", "F02")]
    public void F02_AppHttpClientFactory_NullOrWhitespaceProfileName_FallsBackToDefault()
    {
        using var factory = new AppHttpClientFactory();

        using var emptyClient = factory.CreateClient("");
        using var wsClient = factory.CreateClient("   ");

        emptyClient.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        wsClient.Timeout.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    [Trait("Feature", "F02")]
    public void F02_RobloxApiHandler_DoesNotFollow302RedirectsOrPersistCookies()
    {
        using var factory = new AppHttpClientFactory();
        factory.RobloxApiHandler.AllowAutoRedirect.Should().BeFalse();
        factory.RobloxApiHandler.UseCookies.Should().BeFalse();

        Action nullFactory = () => _ = new RobloxAuthService((IAppHttpClientFactory)null!);
        nullFactory.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    [Trait("Feature", "F02")]
    public async Task F02_AppUpdateService_UntrustedHostOrMissingSha256_RefusesDownloadOrExecution()
    {
        using var sandbox = new TestSandboxPaths();
        AppUpdateService.IsAllowedGitHubDownloadUrl("https://evil.com/app.exe").Should().BeFalse();
        AppUpdateService.IsAllowedGitHubWebUrl("http://github.com/MeowHappyHappyHappy/BaBaBooeyStrap").Should().BeFalse();

        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();
        var service = new AppUpdateService(sandbox, client, Logger.Current);

        var untrustedInfo = new AppUpdateInfo(
            new Version(2, 0, 0, 0),
            new Version(2, 1, 0, 0),
            "v2.1.0",
            "Notes",
            "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases",
            "https://evil.com/app.exe",
            "app.exe",
            2048,
            true,
            "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef");

        Func<Task> untrustedAct = () => service.DownloadAndScheduleInstallAsync(untrustedInfo);
        await untrustedAct.Should().ThrowAsync<InvalidOperationException>();

        var missingShaInfo = untrustedInfo with
        {
            AssetDownloadUrl = "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases/download/v2.1.0/app.exe",
            AssetSha256 = null
        };
        string? missingResult = await service.DownloadAndScheduleInstallAsync(missingShaInfo);
        missingResult.Should().BeNull();
        Directory.Exists(Path.Combine(sandbox.Base, "Updates")).Should().BeFalse();
    }

    [Fact]
    [Trait("Feature", "F02")]
    public async Task F02_AppUpdateService_NonPePayloadOrHttp500_AbortsAndCleansStaging()
    {
        using var sandbox = new TestSandboxPaths();
        byte[] nonPeBytes = new byte[2048];
        Encoding.ASCII.GetBytes("NOT_A_PE_FILE").CopyTo(nonPeBytes, 0);
        string sha = Convert.ToHexString(SHA256.HashData(nonPeBytes)).ToLowerInvariant();

        const string dlUrl = "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases/download/v2.1.0/fake.exe";
        var handler = new MockHttpMessageHandler();
        handler.WhenGet(dlUrl).RespondWithBytes(nonPeBytes);

        using var client = handler.ToHttpClient();
        var service = new AppUpdateService(sandbox, client, Logger.Current);
        var info = new AppUpdateInfo(
            new Version(2, 0, 0, 0),
            new Version(2, 1, 0, 0),
            "v2.1.0",
            "Notes",
            "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases",
            dlUrl,
            "fake.exe",
            nonPeBytes.Length,
            true,
            sha);

        Func<Task> act = () => service.DownloadAndScheduleInstallAsync(info);
        await act.Should().ThrowAsync<InvalidDataException>().WithMessage("*PE executable*");

        string updatesDir = Path.Combine(sandbox.Base, "Updates");
        if (Directory.Exists(updatesDir))
        {
            Directory.GetDirectories(updatesDir, "staging_*").Should().BeEmpty();
        }
    }

    // =========================================================================
    // Feature #3 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_CrossProcessFileLock_AcquireAsync_CancelledOrTimedOut_ThrowsWithoutLeakingEntry()
    {
        using var sandbox = new TestSandboxPaths();
        string lockFile = Path.Combine(sandbox.Base, "contested_async_lock.json");

        await using (var held = await CrossProcessFileLock.AcquireAsync(lockFile))
        {
            using var preCanceled = new CancellationTokenSource();
            preCanceled.Cancel();
            Func<Task> preCancelAct = async () => await CrossProcessFileLock.AcquireAsync(lockFile, TimeSpan.FromSeconds(5), preCanceled.Token);
            await preCancelAct.Should().ThrowAsync<OperationCanceledException>();

            Func<Task> timeoutAct = async () => await CrossProcessFileLock.AcquireAsync(lockFile, TimeSpan.FromMilliseconds(50));
            await timeoutAct.Should().ThrowAsync<TimeoutException>();
        }

        await using var reacquired = await CrossProcessFileLock.AcquireAsync(lockFile, TimeSpan.FromSeconds(2));
        reacquired.Should().NotBeNull();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_CrossProcessFileLock_AtomicWriteAsync_LeavesZeroTmpFilesAndPreservesReadOnlyError()
    {
        using var sandbox = new TestSandboxPaths();
        string targetFile = Path.Combine(sandbox.Base, "atomic_async_target.txt");

        await CrossProcessFileLock.AtomicWriteAsync(
            targetFile,
            async (tmp, token) => await File.WriteAllTextAsync(tmp, "initial-async-content", token));

        File.ReadAllText(targetFile).Should().Be("initial-async-content");
        Directory.GetFiles(sandbox.Base, "*.tmp").Should().BeEmpty();

        File.SetAttributes(targetFile, FileAttributes.ReadOnly);
        try
        {
            Func<Task> roAct = () => CrossProcessFileLock.AtomicWriteAsync(
                targetFile,
                async (tmp, token) => await File.WriteAllTextAsync(tmp, "overwrite-attempt", token),
                maxMoveRetries: 0);

            await roAct.Should().ThrowAsync<UnauthorizedAccessException>();
            Directory.GetFiles(sandbox.Base, "*.tmp").Should().BeEmpty();
        }
        finally
        {
            File.SetAttributes(targetFile, FileAttributes.Normal);
        }
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_DpapiAccountStore_CorruptFileRefusesAsyncUpsertAndDelete_WhileRecoveringBackup()
    {
        using var sandbox = new TestSandboxPaths();
        await File.WriteAllBytesAsync(sandbox.AccountsFile, [0xDE, 0xAD, 0xBE, 0xEF, 0x01]);

        var store = new DpapiAccountStore(sandbox.AccountsFile);
        string? backupPath = null;
        store.OnCorruptionRecovered += path => backupPath = path;

        var loaded = await store.LoadAllAsync();
        loaded.Should().BeEmpty();
        store.LastLoadError.Should().NotBeNullOrWhiteSpace();
        backupPath.Should().NotBeNullOrWhiteSpace();
        File.Exists(backupPath!).Should().BeTrue();

        // Rewrite corrupt bytes to test refusing UpsertAsync/DeleteAsync on corrupt store
        await File.WriteAllBytesAsync(sandbox.AccountsFile, [0xBA, 0xAD, 0xF0, 0x0D]);
        Func<Task> upsertAct = () => store.UpsertAsync(new RobloxAccount { UserId = 1, Username = "U", Cookie = "C" });
        await upsertAct.Should().ThrowAsync<InvalidOperationException>();

        await File.WriteAllBytesAsync(sandbox.AccountsFile, [0xBA, 0xAD, 0xF0, 0x0D]);
        Func<Task> deleteAct = () => store.DeleteAsync(Guid.NewGuid());
        await deleteAct.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_JoinTargetStore_CorruptJson_BacksUpAndRefusesUpsertAsyncAndDeleteAsync()
    {
        using var sandbox = new TestSandboxPaths();
        await File.WriteAllTextAsync(sandbox.TargetsFile, "{ invalid json [");

        var store = new JoinTargetStore(sandbox.TargetsFile);
        string? backupPath = null;
        store.OnCorruptionRecovered += path => backupPath = path;

        var targets = await store.LoadAllAsync();
        targets.Should().BeEmpty();
        store.LastLoadError.Should().NotBeNullOrWhiteSpace();
        backupPath.Should().NotBeNullOrWhiteSpace();
        File.Exists(backupPath!).Should().BeTrue();

        await File.WriteAllTextAsync(sandbox.TargetsFile, "{ invalid json [");
        Func<Task> upsertAct = () => store.UpsertAsync(new SavedJoinTarget { Id = Guid.NewGuid(), Name = "Bad", TargetInput = "1" });
        await upsertAct.Should().ThrowAsync<InvalidOperationException>();

        await File.WriteAllTextAsync(sandbox.TargetsFile, "{ invalid json [");
        Func<Task> deleteAct = () => store.DeleteAsync(Guid.NewGuid());
        await deleteAct.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_AsyncStores_ConcurrentContention_12WorkersNoCorruptionOrDeadlock()
    {
        using var sandbox = new TestSandboxPaths();
        var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
        var joinStore = new JoinTargetStore(sandbox.TargetsFile);

        var workers = Enumerable.Range(0, 12).Select(async i =>
        {
            var mgr = new SettingsStore(sandbox.SettingsFile);
            await mgr.LoadAsync(alertFailure: false);
            mgr.Prop.MultiInstanceLaunchDelayMs = 1000 + i;
            await mgr.SaveAsync();

            await accountStore.UpsertAsync(new RobloxAccount
            {
                Id = Guid.NewGuid(),
                UserId = 1000 + i,
                Username = $"Worker{i}",
                Cookie = $"cookie_{i}"
            });

            await joinStore.UpsertAsync(new SavedJoinTarget
            {
                Id = Guid.NewGuid(),
                Name = $"Target{i}",
                TargetInput = $"{1818 + i}",
                PlaceId = 1818 + i
            });
        }).ToArray();

        await Task.WhenAll(workers);

        var finalSettings = new SettingsStore(sandbox.SettingsFile);
        await finalSettings.LoadAsync(alertFailure: false);
        finalSettings.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);

        (await accountStore.LoadAllAsync()).Should().HaveCount(12);
        (await joinStore.LoadAllAsync()).Should().HaveCount(12);
    }

    // =========================================================================
    // Feature #4 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F04")]
    public async Task F04_CdnMirrorSelector_CaptivePortalHtmlOnVersionAndHead_RejectsMirror()
    {
        var handler = new MockHttpMessageHandler();
        // Captive portal on mirror[0]: 200 text/html on /versionStudio and /version, 200 text/plain on HEAD /
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio")
            .RespondWithString("<html>Portal</html>", "text/html", HttpStatusCode.OK);
        handler.WhenGet("https://setup.rbxcdn.com/version")
            .RespondWithString("<html>Portal</html>", "text/html", HttpStatusCode.OK);
        handler.When(HttpMethod.Head, "https://setup.rbxcdn.com/")
            .RespondWithString("OK", "text/plain", HttpStatusCode.OK);

        // Healthy mirror[1]
        handler.WhenGet("https://setup-cf.rbxcdn.com/versionStudio")
            .RespondWithString("version-012732894899482c");

        handler.WhenGet("https://setup-ak.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://setup-aws.rbxcdn.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);
        handler.WhenGet("https://s3.amazonaws.com/setup.roblox.com/").RespondWithStatus(HttpStatusCode.ServiceUnavailable);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        string chosen = await selector.ResolveOptimalCdnUrlAsync(forceRefresh: true);
        chosen.Should().Be("https://setup-cf.rbxcdn.com");
    }

    [Fact]
    [Trait("Feature", "F04")]
    public async Task F04_PackageDeploymentStep_LockedTargetDirectory_PreservesExistingAndReportsLockedError()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-locked-boundary";
        string targetDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string lockedExe = Path.Combine(targetDir, "RobloxPlayerBeta.exe");
        await File.WriteAllBytesAsync(lockedExe, [0x4D, 0x5A, 0x99]);

        var (handler, _) = CreateCompletePlayerServer("https://setup.rbxcdn.com", versionGuid);
        using var client = handler.ToHttpClient();

        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
        var step = new PackageDeploymentStep(sandbox, stateMgr, robloxStateMgr, client, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        using (new FileStream(lockedExe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await step.ExecuteAsync(ctx);
        }

        ctx.FailureReason.Should().Contain("locked");
        File.ReadAllBytes(lockedExe).Should().Equal([0x4D, 0x5A, 0x99]);
        Directory.GetDirectories(sandbox.Versions, "*.staging_*").Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F04")]
    public async Task F04_PackageDeploymentStep_IncompleteStaging_AbortsBeforeSwapAndPreservesExisting()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-incomplete-staging";
        string targetDir = sandbox.GetVersionDirectory(versionGuid);
        Directory.CreateDirectory(targetDir);
        string sentinel = Path.Combine(targetDir, "sentinel.txt");
        await File.WriteAllTextAsync(sentinel, "intact");

        byte[] appZip = BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]));
        string md5 = Convert.ToHexString(MD5.HashData(appZip)).ToLowerInvariant();
        string manifest = $"v0\nRobloxApp.zip\n{md5}\n{appZip.Length}\n{appZip.Length}\n";

        var handler = new MockHttpMessageHandler();
        handler.WhenGet($"https://setup.rbxcdn.com/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"https://setup.rbxcdn.com/{versionGuid}-RobloxApp.zip").RespondWithBytes(appZip);

        using var client = handler.ToHttpClient();
        var step = new PackageDeploymentStep(sandbox, new JsonManager<State>(sandbox.StateFile), new JsonManager<RobloxState>(sandbox.RobloxStateFile), client, Logger.Current);
        var ctx = new BootstrapPipelineContext(new LaunchSettings(), new Settings(), isStudio: false)
        {
            ExistingVersionGuid = versionGuid,
            ResolvedVersionGuid = versionGuid,
            CdnBaseUrl = "https://setup.rbxcdn.com",
            CdnMirrors = ["https://setup.rbxcdn.com"],
            RequiresDownload = true
        };

        await step.ExecuteAsync(ctx);

        ctx.FailureReason.Should().NotBeNullOrWhiteSpace();
        File.ReadAllText(sentinel).Should().Be("intact");
        Directory.GetDirectories(sandbox.Versions, "*.staging_*").Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F04")]
    public async Task F04_PackageDownloader_AllMirrorsExhaustedOrHttpRedirect_ThrowsInvalidDataOrInvalidOperation()
    {
        using var sandbox = new TestSandboxPaths();
        const string versionGuid = "version-dl-fail";
        var records = new[] { new PackageRecord("RobloxApp.zip", "0123456789abcdef0123456789abcdef", 16, 16) };

        var handler = new MockHttpMessageHandler();
        handler.WhenGet($"https://m1.rbxcdn.com/{versionGuid}-RobloxApp.zip").RespondWithStatus(HttpStatusCode.NotFound);
        handler.WhenGet($"https://m2.rbxcdn.com/{versionGuid}-RobloxApp.zip").RespondWithStatus(HttpStatusCode.NotFound);

        using var client = handler.ToHttpClient();
        var downloader = new PackageDownloader();
        string dest = Path.Combine(sandbox.Downloads, versionGuid);

        Func<Task> all404Act = () => downloader.DownloadPackagesWithFallbackAsync(
            client,
            ["https://m1.rbxcdn.com", "https://m2.rbxcdn.com"],
            versionGuid,
            records,
            dest);
        await all404Act.Should().ThrowAsync<InvalidDataException>();

        Func<Task> httpSchemeAct = () => downloader.DownloadPackagesWithFallbackAsync(
            client,
            ["http://insecure.rbxcdn.com"],
            versionGuid,
            records,
            dest);
        await httpSchemeAct.Should().ThrowAsync<InvalidOperationException>();

        if (Directory.Exists(dest))
        {
            Directory.GetFiles(dest, "*.part").Should().BeEmpty();
        }
    }

    [Fact]
    [Trait("Feature", "F04")]
    public async Task F04_VersionCheckStep_UnsafeRemoteVersionGuid_RejectedBeforePathResolution()
    {
        using var sandbox = new TestSandboxPaths();
        foreach (string unsafeGuid in new[] { "../evil", "version-bad/../../x" })
        {
            var handler = new MockHttpMessageHandler();
            handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
                .RespondWithJson(new { version = "0.731.0.1", clientVersionUpload = unsafeGuid });
            using var client = handler.ToHttpClient();

            var settingsMgr = new SettingsStore(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);
            var step = new VersionCheckStep(sandbox, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current);
            var ctx = new BootstrapPipelineContext(new LaunchSettings(), settingsMgr.Prop, isStudio: false);

            await step.ExecuteAsync(ctx);

            ctx.FailureReason.Should().Contain("Invalid remote version GUID");
            ctx.RequiresDownload.Should().BeFalse();
        }
    }

    // =========================================================================
    // Feature #5 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F05")]
    public void F05_LaunchSettings_PrunedBloxshadeFlag_IsNotExposedAndIgnored()
    {
        typeof(LaunchSettings).GetProperty("BloxshadeFlag").Should().BeNull();

        var bloxshade = new LaunchSettings(["-bloxshade"]);
        bloxshade.RobloxLaunchMode.Should().Be(LaunchMode.None);
        bloxshade.TestModeFlag.Active.Should().BeFalse();

        var unsafeStudio = new LaunchSettings(["-studio", "bad\"path"]);
        unsafeStudio.RobloxLaunchMode.Should().Be(LaunchMode.Studio);
        unsafeStudio.RobloxLaunchArgs.Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_DisabledOrAlreadyUpToDate_SkipsZeroNetworkOrReturnsUpToDate()
    {
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = false;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using (var disabledSvc = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current))
        {
            var disabledRes = await disabledSvc.PrefetchOnceAsync();
            disabledRes.Status.Should().Be(PrefetchStatus.SkippedDisabled);
            handler.RecordedRequests.Should().BeEmpty();
        }

        const string installedGuid = "version-already-uptodate";
        string versionDir = sandbox.GetVersionDirectory(installedGuid);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllBytesAsync(Path.Combine(versionDir, "RobloxPlayerBeta.exe"), [0x4D, 0x5A]);
        robloxStateMgr.Prop.Player.VersionGuid = installedGuid;
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;

        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.731.0.1", clientVersionUpload = installedGuid });

        using var upToDateSvc = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        var upToDateRes = await upToDateSvc.PrefetchOnceAsync();
        upToDateRes.Status.Should().Be(PrefetchStatus.UpToDate);
        upToDateRes.VersionGuid.Should().Be(installedGuid);
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_RestrictedChannel404_FallsBackToProductionHostAndChannel()
    {
        using var sandbox = new TestSandboxPaths();
        const string prodGuid = "version-prefetch-prod-fallback";
        byte[] appZip = BuildZip(("RobloxPlayerBeta.exe", [0x4D, 0x5A]));
        string manifest = BuildManifest(("RobloxApp.zip", appZip));

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("https://clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithStatus(HttpStatusCode.InternalServerError);
        handler.WhenGet("https://clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithJson(new { version = "0.731.0.2", clientVersionUpload = prodGuid });
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zmissing")
            .RespondWithStatus(HttpStatusCode.NotFound);
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio").RespondWithString("version-012732894899482c");
        handler.WhenGet($"https://setup.rbxcdn.com/{prodGuid}-rbxPkgManifest.txt").RespondWithString(manifest);
        handler.WhenGet($"https://setup.rbxcdn.com/{prodGuid}-RobloxApp.zip").RespondWithBytes(appZip);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        settingsMgr.Prop.Channel = "zmissing";
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using var svc = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        var res = await svc.PrefetchOnceAsync();

        res.Status.Should().Be(PrefetchStatus.Prefetched);
        res.VersionGuid.Should().Be(prodGuid);
        File.Exists(Path.Combine(sandbox.Downloads, prodGuid, "RobloxApp.zip")).Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_NetworkFailureOrCorruptManifest_ReturnsFailedWithoutThrowing()
    {
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("clientsettings.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithStatus(HttpStatusCode.InternalServerError);
        handler.WhenGet("clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer")
            .RespondWithStatus(HttpStatusCode.InternalServerError);

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        using var svc = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        var res = await svc.PrefetchOnceAsync();

        res.Status.Should().Be(PrefetchStatus.Failed);
        res.Message.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    [Trait("Feature", "F05")]
    public async Task F05_BackgroundPrefetchService_DisposeDuringOrBeforePrefetch_ThrowsObjectDisposedAndCancelsIdle()
    {
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);
        var settingsMgr = new SettingsStore(sandbox.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(sandbox.RobloxStateFile);

        var svc = new BackgroundPrefetchService(sandbox, settingsMgr, robloxStateMgr, client, selector, logger: Logger.Current);
        svc.StartIdlePrefetch(initialDelay: TimeSpan.FromSeconds(30));
        svc.Dispose();

        Func<Task> act = () => svc.PrefetchOnceAsync();
        await act.Should().ThrowAsync<ObjectDisposedException>();
    }

    // =========================================================================
    // Feature #6 Boundaries (5 Tests)
    // =========================================================================

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_ForceFalseAndNilOrWhitespaceLocale_ReturnsNull()
    {
        foreach (string raw in new[] { "", "   ", "nil", "NIL" })
        {
            var settings = new Settings
            {
                ForceRobloxLanguage = false,
                Locale = raw
            };
            RobloxLocaleResolver.ResolveEffectiveLocale(settings).Should().BeNull();
        }
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_UnsafeCharactersInLocale_RejectedAsNull()
    {
        foreach (string unsafeLocale in new[] { "en us", "en\"us", "en+us", "en:us", "en\nus" })
        {
            RobloxLocaleResolver.NormalizeLocale(unsafeLocale).Should().BeNull($"unsafe locale '{unsafeLocale}' must be rejected");
        }
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_RobloxLocaleResolver_NullSettings_ThrowsArgumentNullException()
    {
        Action act = () => RobloxLocaleResolver.ResolveEffectiveLocale(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_PlaceLauncherUriBuilder_RejectsUnsafeLocaleTokens()
    {
        foreach (string badLocale in new[] { "en+us", "en:us", "en us", "" })
        {
            var builder = new PlaceLauncherUriBuilder
            {
                PlaceId = 1818,
                RobloxLocale = badLocale,
                GameLocale = "en_us"
            };
            Action act = () => builder.BuildProtocolUri();
            act.Should().Throw<InvalidOperationException>($"unsafe RobloxLocale '{badLocale}' must throw");
        }
    }

    [Fact]
    [Trait("Feature", "F06")]
    public void F06_Settings_Deprecated1xLocaleAdjacentStubs_NotSerializedInV2Json()
    {
        using var sandbox = new TestSandboxPaths();
        var store = new SettingsStore(sandbox.SettingsFile);
        store.Prop.ForceRobloxLanguage = true;
        store.Prop.Locale = "zh-TW";
        store.Save();

        string json = File.ReadAllText(sandbox.SettingsFile);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("ForceRobloxLanguage").GetBoolean().Should().BeTrue();
        doc.RootElement.GetProperty("Locale").GetString().Should().Be("zh-TW");

        foreach (string obsoleteKey in new[]
        {
            "DistributorType",
            "WebEnvironment",
            "RobloxTheme",
            "EnableRobloxBackgroundApp",
            "ForceLocalData",
            "StaticDirectory",
            "AllowCookieAccess",
            "EnableAnalytics",
            "UseDisableAppPatch"
        })
        {
            doc.RootElement.TryGetProperty(obsoleteKey, out _).Should().BeFalse();
        }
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
        }

        handler.WhenGet($"{cdnBase}/{versionGuid}-rbxPkgManifest.txt").RespondWithString(manifestSb.ToString());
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
