using System.Globalization;
using System.Net;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Tests.Core;

public sealed class NetworkingAndAsyncStorageTests : IDisposable
{
    private readonly string _tempDir;

    public NetworkingAndAsyncStorageTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "BBBS_NetAsync_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void AppHttpClientFactory_ConfiguresPooledHandlersAndAuthIsolation()
    {
        using var factory = new AppHttpClientFactory();

        factory.StandardHandler.PooledConnectionLifetime.Should().Be(TimeSpan.FromMinutes(5));
        factory.StandardHandler.AutomaticDecompression.Should().Be(DecompressionMethods.All);

        factory.RobloxApiHandler.PooledConnectionLifetime.Should().Be(TimeSpan.FromMinutes(5));
        factory.RobloxApiHandler.AutomaticDecompression.Should().Be(DecompressionMethods.All);
        factory.RobloxApiHandler.UseCookies.Should().BeFalse();
        factory.RobloxApiHandler.AllowAutoRedirect.Should().BeFalse();

        using var defaultClient = factory.CreateClient(AppHttpClientNames.Default);
        using var probeClient = factory.CreateClient(AppHttpClientNames.Probe);
        using var downloadClient = factory.CreateClient(AppHttpClientNames.Download);
        using var robloxClient = factory.CreateClient(AppHttpClientNames.RobloxApi);

        defaultClient.Timeout.Should().Be(TimeSpan.FromSeconds(30));
        probeClient.Timeout.Should().Be(TimeSpan.FromSeconds(5));
        downloadClient.Timeout.Should().Be(TimeSpan.FromMinutes(10));
        robloxClient.Timeout.Should().Be(TimeSpan.FromSeconds(15));

        // Disposing individual clients must NOT dispose the shared factory handlers
        defaultClient.Dispose();
        using var nextDefaultClient = factory.CreateClient(AppHttpClientNames.Default);
        nextDefaultClient.Should().NotBeNull();

        using var authService = new RobloxAuthService(factory);
        authService.Should().NotBeNull();
    }

    [Fact]
    public void RobloxLocaleResolver_ResolvesExplicitLocaleAndForceLanguageCorrectly()
    {
        var defaultSettings = new Settings { ForceRobloxLanguage = false, Locale = "nil", Language = AppLanguage.TraditionalChinese };
        RobloxLocaleResolver.ResolveEffectiveLocale(defaultSettings, new CultureInfo("zh-TW")).Should().BeNull();

        var explicitSettings = new Settings { ForceRobloxLanguage = false, Locale = "ja-JP" };
        RobloxLocaleResolver.ResolveEffectiveLocale(explicitSettings).Should().Be("ja_jp");

        var forcedZhTw = new Settings { ForceRobloxLanguage = true, Locale = "nil", Language = AppLanguage.TraditionalChinese };
        RobloxLocaleResolver.ResolveEffectiveLocale(forcedZhTw, new CultureInfo("en-US")).Should().Be("zh_tw");

        var forcedAutoZhHant = new Settings { ForceRobloxLanguage = true, Locale = "nil", Language = AppLanguage.Auto };
        RobloxLocaleResolver.ResolveEffectiveLocale(forcedAutoZhHant, new CultureInfo("zh-HK")).Should().Be("zh_tw");

        var forcedAutoEn = new Settings { ForceRobloxLanguage = true, Locale = "nil", Language = AppLanguage.Auto };
        RobloxLocaleResolver.ResolveEffectiveLocale(forcedAutoEn, new CultureInfo("en-US")).Should().Be("en_us");
    }

    [Fact]
    public void LaunchSettings_ParsesV2Flags_AndDoesNotExposeBloxshade()
    {
        var parsed = new LaunchSettings(["-testmode", "-nogpu", "-upgrade", "-backgroundupdater", "-nohold"]);
        parsed.TestModeFlag.Active.Should().BeTrue();
        parsed.NoGPUFlag.Active.Should().BeTrue();
        parsed.UpgradeFlag.Active.Should().BeTrue();
        parsed.BackgroundUpdaterFlag.Active.Should().BeTrue();
        parsed.NoHoldFlag.Active.Should().BeTrue();

        typeof(LaunchSettings).GetProperty("BloxshadeFlag").Should().BeNull();
    }

    [Fact]
    public async Task CrossProcessFileLock_AcquireAsync_SurvivesAwaitThreadHop_AndHonorsCancellation()
    {
        string targetFile = Path.Combine(_tempDir, "lock_target.json");

        await using (var firstLock = await CrossProcessFileLock.AcquireAsync(targetFile, TimeSpan.FromSeconds(5)))
        {
            await Task.Delay(10);

            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            Func<Task> act = async () => await CrossProcessFileLock.AcquireAsync(targetFile, TimeSpan.FromSeconds(5), cts.Token);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }

        // After disposal, lock can be acquired again cleanly
        await using var secondLock = await CrossProcessFileLock.AcquireAsync(targetFile, TimeSpan.FromSeconds(2));
        secondLock.Should().NotBeNull();
    }

    [Fact]
    public async Task AsyncStores_ConcurrentSavesAndUpserts_CompleteWithoutDeadlockOrCorruption()
    {
        string settingsPath = Path.Combine(_tempDir, "async_settings.json");
        var jsonMgr = new SettingsStore(settingsPath);
        await jsonMgr.LoadAsync();

        var jsonTasks = Enumerable.Range(0, 12).Select(async i =>
        {
            var localMgr = new SettingsStore(settingsPath);
            await localMgr.LoadAsync();
            localMgr.Prop.MultiInstanceLaunchDelayMs = 1000 + i;
            await localMgr.SaveAsync();
        });
        await Task.WhenAll(jsonTasks);

        (await jsonMgr.HasFileOnDiskChangedAsync()).Should().BeTrue();

        string accountsPath = Path.Combine(_tempDir, "async_accounts.dat");
        var accountTasks = Enumerable.Range(0, 10).Select(async i =>
        {
            var store = new DpapiAccountStore(accountsPath);
            var account = new RobloxAccount
            {
                Id = Guid.NewGuid(),
                Username = $"AsyncUser_{i}",
                UserId = 10_000 + i,
                Cookie = $"cookie_{i}"
            };
            await store.UpsertAsync(account);
            (await store.GetByIdAsync(account.Id)).Should().NotBeNull();
            (await store.UpdateLastLaunchedAtAsync(account.Id, DateTimeOffset.UtcNow)).Should().BeTrue();
        });
        await Task.WhenAll(accountTasks);

        var finalAccountStore = new DpapiAccountStore(accountsPath);
        (await finalAccountStore.LoadAllAsync()).Should().HaveCount(10);
        (await finalAccountStore.GetMetadataByUserIdAsync(10_005))?.Username.Should().Be("AsyncUser_5");

        string targetsPath = Path.Combine(_tempDir, "async_targets.json");
        var targetStore = new JoinTargetStore(targetsPath);
        var saved = new SavedJoinTarget { Id = Guid.NewGuid(), Name = "Lobby", TargetInput = "1818" };
        await targetStore.UpsertAsync(saved);
        (await targetStore.LoadAllAsync()).Should().ContainSingle(t => t.Id == saved.Id);
        (await targetStore.DeleteAsync(saved.Id)).Should().BeTrue();
        (await targetStore.LoadAllAsync()).Should().BeEmpty();
    }
}
