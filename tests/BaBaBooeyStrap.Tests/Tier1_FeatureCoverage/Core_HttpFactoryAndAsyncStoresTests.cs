using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.App.DependencyInjection;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F02")]
public sealed class Core_HttpFactoryAndAsyncStoresTests
{
    // =========================================================================
    // Feature #2: Shared DI SocketsHttpHandler / IAppHttpClientFactory
    // =========================================================================

    [Fact]
    public void F02_AppHttpClientFactory_Profiles_ConfigureTimeoutsAndCookieRedirectIsolation()
    {
        using var factory = new AppHttpClientFactory();

        using HttpClient defaultClient = factory.CreateClient(AppHttpClientNames.Default);
        using HttpClient probeClient = factory.CreateClient(AppHttpClientNames.Probe);
        using HttpClient downloadClient = factory.CreateClient(AppHttpClientNames.Download);
        using HttpClient robloxApiClient = factory.CreateClient(AppHttpClientNames.RobloxApi);

        defaultClient.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        probeClient.Timeout.Should().Be(TimeSpan.FromSeconds(5));
        downloadClient.Timeout.Should().Be(TimeSpan.FromMinutes(10));
        robloxApiClient.Timeout.Should().Be(TimeSpan.FromSeconds(15));

        factory.StandardHandler.PooledConnectionLifetime.Should().Be(TimeSpan.FromMinutes(5));
        factory.StandardHandler.AutomaticDecompression.Should().Be(DecompressionMethods.All);

        factory.RobloxApiHandler.UseCookies.Should().BeFalse();
        factory.RobloxApiHandler.AllowAutoRedirect.Should().BeFalse();
        factory.RobloxApiHandler.PooledConnectionLifetime.Should().Be(TimeSpan.FromMinutes(5));
        factory.RobloxApiHandler.AutomaticDecompression.Should().Be(DecompressionMethods.All);
    }

    [Fact]
    public void F02_AppHttpClientFactory_DisposingClients_DoesNotDisposeSharedHandlers()
    {
        using var factory = new AppHttpClientFactory();

        foreach (string profile in new[]
        {
            AppHttpClientNames.Default,
            AppHttpClientNames.Probe,
            AppHttpClientNames.Download,
            AppHttpClientNames.RobloxApi
        })
        {
            using HttpClient client = factory.CreateClient(profile);
            client.Should().NotBeNull();
        }

        // Handlers must remain active and usable after client wrappers are disposed
        using HttpClient subsequentDefault = factory.CreateClient(AppHttpClientNames.Default);
        using HttpClient subsequentApi = factory.CreateClient(AppHttpClientNames.RobloxApi);
        subsequentDefault.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        subsequentApi.Timeout.Should().Be(TimeSpan.FromSeconds(15));
        factory.RobloxApiHandler.UseCookies.Should().BeFalse();
    }

    [Fact]
    public async Task F02_DiServices_ConstructedWithFactory_ExecuteMockedWorkflows()
    {
        using var sandbox = new TestSandboxPaths();
        var handler = new MockHttpMessageHandler();
        handler.WhenGet("users.roblox.com/v1/users/authenticated")
            .RespondWithJson(new { id = 1001L, name = "FactoryUser", displayName = "Factory User" });
        handler.WhenGet("https://setup.rbxcdn.com/versionStudio")
            .RespondWithString("version-012732894899482c");

        IAppHttpClientFactory mockFactory = new DelegateHttpClientFactory(_ => handler.ToHttpClient());

        using var authService = new RobloxAuthService(mockFactory);
        var selector = new CdnMirrorSelector(mockFactory);
        var updateService = new AppUpdateService(sandbox, mockFactory, Logger.Current);

        var user = await authService.GetAuthenticatedUserAsync(".ROBLOSECURITY=cookie");
        string mirror = await selector.ResolveOptimalCdnUrlAsync();

        user.Name.Should().Be("FactoryUser");
        mirror.Should().Be("https://setup.rbxcdn.com");
        updateService.CurrentVersion.Should().Be(new Version(2, 1, 10, 0));
    }

    [Fact]
    public async Task F02_AppUpdateService_WithInjectedHttpClient_ParsesReleaseAndVerifiesSha256()
    {
        using var sandbox = new TestSandboxPaths();
        const string expectedSha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        var handler = new MockHttpMessageHandler();
        handler.WhenGet("api.github.com/repos/MeowHappyHappyHappy/BaBaBooeyStrap/releases/latest")
            .RespondWithJson(new
            {
                tag_name = "v2.1.0",
                html_url = "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases/tag/v2.1.0",
                body = "Release notes",
                assets = new[]
                {
                    new
                    {
                        name = "BaBaBooeyStrap-win-x64.exe",
                        browser_download_url = "https://github.com/MeowHappyHappyHappy/BaBaBooeyStrap/releases/download/v2.1.0/BaBaBooeyStrap-win-x64.exe",
                        size = 2048L,
                        digest = (string?)null
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        browser_download_url = "https://objects.githubusercontent.com/checksums/SHA256SUMS.txt",
                        size = 128L,
                        digest = (string?)null
                    }
                }
            });
        handler.WhenGet("objects.githubusercontent.com/checksums/SHA256SUMS.txt")
            .RespondWithString($"{expectedSha}  BaBaBooeyStrap-win-x64.exe\n");

        using var client = handler.ToHttpClient();
        var service = new AppUpdateService(sandbox, client, Logger.Current, currentVersionOverride: new Version(2, 0, 0, 0));

        var updateInfo = await service.CheckForUpdateAsync();

        updateInfo.IsUpdateAvailable.Should().BeTrue();
        updateInfo.LatestVersion.Should().Be(new Version(2, 1, 0, 0));
        updateInfo.AssetFileName.Should().Be("BaBaBooeyStrap-win-x64.exe");
        updateInfo.AssetSha256.Should().Be(expectedSha);
        updateInfo.HtmlUrl.Should().StartWith("https://github.com/");
    }

    // =========================================================================
    // Feature #3: Async Stores & CrossProcessFileLock
    // =========================================================================

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_CrossProcessFileLock_AcquireAsync_SerializesAcrossAwaitAndReleasesOnDisposeAsync()
    {
        using var sandbox = new TestSandboxPaths();
        string lockTarget = Path.Combine(sandbox.Base, "async_lock_target.json");

        int insideCount = 0;
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFirstExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondAcquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var t1 = Task.Run(async () =>
        {
            await using var scope = await CrossProcessFileLock.AcquireAsync(lockTarget);
            Interlocked.Increment(ref insideCount).Should().Be(1);
            firstEntered.TrySetResult();
            await Task.Yield();
            await allowFirstExit.Task;
            Interlocked.Decrement(ref insideCount);
        });

        await firstEntered.Task;

        var t2 = Task.Run(async () =>
        {
            await using var scope = await CrossProcessFileLock.AcquireAsync(lockTarget);
            Interlocked.Increment(ref insideCount).Should().Be(1);
            secondAcquired.TrySetResult();
            Interlocked.Decrement(ref insideCount);
        });

        await Task.Delay(60);
        secondAcquired.Task.IsCompleted.Should().BeFalse("second AcquireAsync must wait until first await-using scope disposes");

        allowFirstExit.TrySetResult();
        await Task.WhenAll(t1, t2);
        secondAcquired.Task.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_CrossProcessFileLock_SyncReentrancy_AllowsSameThreadNestedAcquire()
    {
        using var sandbox = new TestSandboxPaths();
        string lockTarget = Path.Combine(sandbox.Base, "reentrant_target.json");

        using var outer = CrossProcessFileLock.Acquire(lockTarget);
        using (var inner = CrossProcessFileLock.Acquire(lockTarget))
        {
            inner.Should().NotBeNull();
        }

        // After inner disposes, outer must still block another thread
        var otherThreadTask = Task.Run(() =>
        {
            Action act = () =>
            {
                using var _ = CrossProcessFileLock.Acquire(lockTarget, TimeSpan.FromMilliseconds(80));
            };
            act.Should().Throw<TimeoutException>();
        });

        await otherThreadTask;
        outer.Dispose();

        // Now another thread can acquire cleanly
        await Task.Run(() =>
        {
            using var after = CrossProcessFileLock.Acquire(lockTarget, TimeSpan.FromSeconds(2));
            after.Should().NotBeNull();
        });
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_JsonManager_AsyncLifecycle_LoadAsyncSaveAsyncHasFileOnDiskChangedAsync()
    {
        using var sandbox = new TestSandboxPaths();
        var mgr = new SettingsStore(sandbox.SettingsFile);

        await mgr.LoadAsync(alertFailure: false);
        mgr.Prop.ThemePalette = ThemePalette.ArcticSlate;
        mgr.Prop.DeveloperMode = true;
        await mgr.SaveAsync();

        (await mgr.HasFileOnDiskChangedAsync()).Should().BeFalse();

        // Modify externally on disk
        await Task.Delay(25);
        await File.WriteAllTextAsync(sandbox.SettingsFile, """{"SettingsVersion":2,"ThemePalette":"DaylightPaper","DeveloperMode":true}""");
        (await mgr.HasFileOnDiskChangedAsync()).Should().BeTrue();

        var reloaded = new SettingsStore(sandbox.SettingsFile);
        await reloaded.LoadAsync(alertFailure: false);
        reloaded.Prop.ThemePalette.Should().Be(ThemePalette.DaylightPaper);
        reloaded.Prop.DeveloperMode.Should().BeTrue();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_DpapiAccountStore_AsyncCrudAndMetadataCache_WorksEndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        var store = new DpapiAccountStore(sandbox.AccountsFile);
        var accId = Guid.NewGuid();
        var account = new RobloxAccount
        {
            Id = accId,
            UserId = 555666L,
            Username = "AsyncPlayer",
            DisplayName = "Async Display",
            Cookie = "_|WARNING:-SUPER-SECRET-COOKIE|_"
        };

        await store.UpsertAsync(account);
        var all = await store.LoadAllAsync();
        all.Should().ContainSingle(a => a.Id == accId && a.Cookie == account.Cookie);

        var fetched = await store.GetByIdAsync(accId);
        fetched.Should().NotBeNull();
        fetched!.Username.Should().Be("AsyncPlayer");

        var stamp = new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        (await store.UpdateLastLaunchedAtAsync(accId, stamp)).Should().BeTrue();

        var meta = await store.GetMetadataByUserIdAsync(555666L);
        meta.Should().NotBeNull();
        meta!.Username.Should().Be("AsyncPlayer");
        meta.Cookie.Should().BeEmpty("GetMetadataByUserIdAsync must strip DPAPI cookie secret");
        meta.LastLaunchedAt.Should().Be(stamp);

        (await store.DeleteAsync(accId)).Should().BeTrue();
        (await store.LoadAllAsync()).Should().BeEmpty();
    }

    [Fact]
    [Trait("Feature", "F03")]
    public async Task F03_JoinTargetStore_AsyncCrud_PersistsAndDeletesTargets()
    {
        using var sandbox = new TestSandboxPaths();
        var store = new JoinTargetStore(sandbox.TargetsFile);
        var targetId = Guid.NewGuid();

        await store.UpsertAsync(new SavedJoinTarget
        {
            Id = targetId,
            Name = "TowerDefense",
            TargetInput = "3260590327",
            PlaceId = 3260590327L
        });

        var loaded = await store.LoadAllAsync();
        loaded.Should().ContainSingle(t => t.Id == targetId && t.PlaceId == 3260590327L);

        await store.SaveAllAsync(
        [
            new SavedJoinTarget { Id = targetId, Name = "TowerDefenseUpdated", TargetInput = "3260590327", PlaceId = 3260590327L }
        ]);
        (await store.LoadAllAsync()).Single().Name.Should().Be("TowerDefenseUpdated");

        (await store.DeleteAsync(targetId)).Should().BeTrue();
        (await store.LoadAllAsync()).Should().BeEmpty();
    }

    private sealed class DelegateHttpClientFactory(Func<string, HttpClient> factory) : IAppHttpClientFactory
    {
        public HttpClient CreateClient(string name = AppHttpClientNames.Default) => factory(name);
    }
}

[Collection("GlobalPathsIsolation")]
[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F02")]
public sealed class Core_AppServiceConfigurationWiringTests
{
    [Fact]
    public void F02_AppServiceConfiguration_CreateCoreServices_WiresSharedFactoryAndServices()
    {
        using var scope = GlobalPathsScope.CreateTemporary();
        var sandbox = (TestSandboxPaths)scope.Sandbox;

        using AppServices services = AppServiceConfiguration.CreateCoreServices(sandbox, initializeGlobalEnvironment: false);

        services.Paths.Should().BeSameAs(sandbox);
        services.HttpClientFactory.Should().NotBeNull();
        services.HttpClient.Should().NotBeNull();
        services.AuthService.Should().NotBeNull();
        services.CdnMirrorSelector.Should().NotBeNull();
        services.BackgroundPrefetchService.Should().NotBeNull();
        services.AppUpdateService.Should().NotBeNull();

        var orchestrator = AppServiceConfiguration.CreateBootstrapperOrchestrator(services);
        orchestrator.Should().NotBeNull();
        services.Orchestrator.Should().BeSameAs(orchestrator);

        File.Exists(sandbox.SettingsFile).Should().BeTrue();
        File.Exists(sandbox.StateFile).Should().BeTrue();
        File.Exists(sandbox.RobloxStateFile).Should().BeTrue();
    }
}
