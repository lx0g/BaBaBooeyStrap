using System.Net;
using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class BackgroundPrefetchServiceTests : IDisposable
{
    private readonly string _tempDir;

    public BackgroundPrefetchServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "BBBS_PrefetchTests_" + Guid.NewGuid().ToString("N"));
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
    public async Task PrefetchOnceAsync_WhenDisabled_SkipsWithoutNetworkCalls()
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = false;
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);

        var handler = new MockHttpMessageHandler();
        using var client = handler.ToHttpClient();
        using var service = new BackgroundPrefetchService(
            paths,
            settingsMgr,
            robloxStateMgr,
            client,
            new StubMirrorSelector("https://setup.rbxcdn.com"),
            logger: Logger.Current);

        var result = await service.PrefetchOnceAsync(ignoreSettingsToggle: false);

        result.Status.Should().Be(PrefetchStatus.SkippedDisabled);
        handler.RecordedRequests.Should().BeEmpty();
    }

    [Fact]
    public async Task PrefetchOnceAsync_WhenEnabled_DownloadsIntoDownloadsOnlyWithoutMutatingVersionsOrState()
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        robloxStateMgr.Prop.Player.VersionGuid = "version-old-installed";

        const string latestGuid = "version-prefetch-new";
        byte[] appZip = Encoding.UTF8.GetBytes("PrefetchedRobloxAppZipBytes");
        string md5 = Convert.ToHexString(MD5.HashData(appZip)).ToLowerInvariant();
        string manifest = $"v0\nRobloxApp.zip\n{md5}\n{appZip.Length}\n{appZip.Length}\n";

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"version":"0.730.0.1","clientVersionUpload":"{{latestGuid}}"}""", Encoding.UTF8, "application/json")
            });
        handler.SetupRoute($"https://setup.rbxcdn.com/{latestGuid}-rbxPkgManifest.txt",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest, Encoding.UTF8) });
        handler.SetupRoute($"https://setup.rbxcdn.com/{latestGuid}-RobloxApp.zip",
            () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(appZip) });

        using var client = handler.ToHttpClient();
        using var service = new BackgroundPrefetchService(
            paths,
            settingsMgr,
            robloxStateMgr,
            client,
            new StubMirrorSelector("https://setup.rbxcdn.com"),
            logger: Logger.Current);

        var result = await service.PrefetchOnceAsync();

        result.Status.Should().Be(PrefetchStatus.Prefetched);
        result.VersionGuid.Should().Be(latestGuid);
        result.PackageCount.Should().Be(1);

        File.Exists(Path.Combine(paths.Downloads, latestGuid, "RobloxApp.zip")).Should().BeTrue();
        Directory.Exists(paths.GetVersionDirectory(latestGuid)).Should().BeFalse("prefetch must never extract into Versions/");
        robloxStateMgr.Prop.Player.VersionGuid.Should().Be("version-old-installed");
    }

    [Fact]
    public async Task PrefetchOnceAsync_WhenAlreadyInstalled_ReturnsUpToDate()
    {
        var paths = new PathProvider(_tempDir);
        const string installedGuid = "version-already-installed";
        string versionDir = paths.GetVersionDirectory(installedGuid);
        Directory.CreateDirectory(versionDir);
        await File.WriteAllBytesAsync(Path.Combine(versionDir, "RobloxPlayerBeta.exe"), [0x4D, 0x5A]);

        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.BackgroundUpdatesEnabled = true;
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);
        robloxStateMgr.Prop.Player.VersionGuid = installedGuid;

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"version":"0.730.0.1","clientVersionUpload":"{{installedGuid}}"}""", Encoding.UTF8, "application/json")
            });

        using var client = handler.ToHttpClient();
        using var service = new BackgroundPrefetchService(
            paths,
            settingsMgr,
            robloxStateMgr,
            client,
            new StubMirrorSelector("https://setup.rbxcdn.com"),
            logger: Logger.Current);

        var result = await service.PrefetchOnceAsync();

        result.Status.Should().Be(PrefetchStatus.UpToDate);
        result.VersionGuid.Should().Be(installedGuid);
    }

    private sealed class StubMirrorSelector(string cdn) : ICdnMirrorSelector
    {
        public Task<string> SelectFastestMirrorAsync(IEnumerable<string> mirrorUrls, HttpClient? client = null, TimeSpan? timeout = null, CancellationToken ct = default)
            => Task.FromResult(cdn);

        public Task<string> ResolveOptimalCdnUrlAsync(CancellationToken ct = default)
            => Task.FromResult(cdn);
    }
}
