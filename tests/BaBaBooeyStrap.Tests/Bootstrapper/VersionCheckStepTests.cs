using System.Net;
using System.Text;
using BaBaBooeyStrap.App.Services.Pipeline;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class VersionCheckStepTests : IDisposable
{
    private readonly string _tempDir;

    public VersionCheckStepTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "BBBS_VersionCheckTests_" + Guid.NewGuid().ToString("N"));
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
    [InlineData(HttpStatusCode.Unauthorized, ChannelChangeMode.ForceSwitch)]
    [InlineData(HttpStatusCode.Forbidden, ChannelChangeMode.ForceSwitch)]
    [InlineData(HttpStatusCode.NotFound, ChannelChangeMode.ForceSwitch)]
    public async Task ExecuteAsync_RestrictedChannel_FallsBackToProductionWhenForceSwitch(
        HttpStatusCode restrictedStatus,
        ChannelChangeMode mode)
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.Channel = "zprivate";
        settingsMgr.Prop.ChannelChangeMode = mode;
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);

        var handler = new MockHttpMessageHandler();
        // Register broader production route BEFORE more specific /channel/ route (MockHttpMessageHandler matches LastOrDefault)
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"0.710.0.1","clientVersionUpload":"version-prod-123"}""", Encoding.UTF8, "application/json")
            });
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zprivate",
            () => new HttpResponseMessage(restrictedStatus));

        using var client = handler.ToHttpClient();
        var step = new VersionCheckStep(paths, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, new StubMirrorSelector());
        var context = new BootstrapPipelineContext(new LaunchSettings(), settingsMgr.Prop, isStudio: false);

        await step.ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        context.Channel.Should().Be("production");
        context.ResolvedVersionGuid.Should().Be("version-prod-123");
        context.RequiresDownload.Should().BeTrue();
        settingsMgr.Prop.Channel.Should().Be("production");
    }

    [Fact]
    public async Task ExecuteAsync_RestrictedChannel_IgnoreMode_DoesNotSwitchChannel()
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.Channel = "zprivate";
        settingsMgr.Prop.ChannelChangeMode = ChannelChangeMode.Ignore;
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"0.710.0.1","clientVersionUpload":"version-prod-123"}""", Encoding.UTF8, "application/json")
            });
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zprivate",
            () => new HttpResponseMessage(HttpStatusCode.Forbidden));

        using var client = handler.ToHttpClient();
        var step = new VersionCheckStep(paths, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, new StubMirrorSelector());
        var context = new BootstrapPipelineContext(new LaunchSettings(), settingsMgr.Prop, isStudio: false);

        await step.ExecuteAsync(context);

        context.FailureReason.Should().NotBeNullOrWhiteSpace();
        context.RequiresDownload.Should().BeFalse();
        settingsMgr.Prop.Channel.Should().Be("zprivate");
    }

    [Fact]
    public async Task ExecuteAsync_RestrictedChannel_PromptMode_HandlesAcceptAndDecline()
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.Channel = "zbeta";
        settingsMgr.Prop.ChannelChangeMode = ChannelChangeMode.Prompt;
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"0.710.0.1","clientVersionUpload":"version-prod-999"}""", Encoding.UTF8, "application/json")
            });
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zbeta",
            () => new HttpResponseMessage(HttpStatusCode.Unauthorized));

        using var client = handler.ToHttpClient();
        var step = new VersionCheckStep(paths, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, new StubMirrorSelector());

        // Declined -> keeps channel and sets IgnoreOutdatedChannel
        var declinedCtx = new BootstrapPipelineContext(
            new LaunchSettings(),
            settingsMgr.Prop,
            isStudio: false,
            channelChangePromptAsync: (_, _) => Task.FromResult(ChannelChangeDecision.KeepCurrentAndIgnore));
        await step.ExecuteAsync(declinedCtx);

        declinedCtx.RequiresDownload.Should().BeFalse();
        settingsMgr.Prop.Channel.Should().Be("zbeta");
        stateMgr.Prop.IgnoreOutdatedChannel.Should().BeTrue();

        // Reset IgnoreOutdatedChannel and test accepted
        stateMgr.Prop.IgnoreOutdatedChannel = false;
        var acceptedCtx = new BootstrapPipelineContext(
            new LaunchSettings(),
            settingsMgr.Prop,
            isStudio: false,
            channelChangePromptAsync: (_, _) => Task.FromResult(ChannelChangeDecision.SwitchToChannel));
        await step.ExecuteAsync(acceptedCtx);

        acceptedCtx.RequiresDownload.Should().BeTrue();
        acceptedCtx.Channel.Should().Be("production");
        acceptedCtx.ResolvedVersionGuid.Should().Be("version-prod-999");
        settingsMgr.Prop.Channel.Should().Be("production");
        stateMgr.Prop.IgnoreOutdatedChannel.Should().BeFalse();
    }

    [Fact]
    public async Task ExecuteAsync_PrimaryApi500_FallsBackToClientSettingsCdn_AndTestModeDoesNotPersistChannel()
    {
        var paths = new PathProvider(_tempDir);
        var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
        settingsMgr.Prop.Channel = "zcanary";
        settingsMgr.Prop.ChannelChangeMode = ChannelChangeMode.ForceSwitch;
        settingsMgr.Save();
        var stateMgr = new JsonManager<State>(paths.StateFile);
        var robloxStateMgr = new JsonManager<RobloxState>(paths.RobloxStateFile);

        var handler = new MockHttpMessageHandler();
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        handler.SetupRoute("clientsettings.roblox.com/v2/client-version/WindowsPlayer/channel/zcanary",
            () => new HttpResponseMessage(HttpStatusCode.NotFound));
        handler.SetupRoute("clientsettingscdn.roblox.com/v2/client-version/WindowsPlayer",
            () => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"0.711.0.1","clientVersionUpload":"version-cdn-fallback"}""", Encoding.UTF8, "application/json")
            });

        using var client = handler.ToHttpClient();
        var step = new VersionCheckStep(paths, settingsMgr, stateMgr, robloxStateMgr, client, Logger.Current, new StubMirrorSelector());
        var context = new BootstrapPipelineContext(new LaunchSettings(["-testmode"]), settingsMgr.Prop, isStudio: false);

        await step.ExecuteAsync(context);

        context.FailureReason.Should().BeNull();
        context.ResolvedVersionGuid.Should().Be("version-cdn-fallback");
        context.Channel.Should().Be("production");
        // TestMode must NOT mutate persisted Settings.Channel
        settingsMgr.Prop.Channel.Should().Be("zcanary");
    }

    private sealed class StubMirrorSelector : ICdnMirrorSelector
    {
        public Task<string> SelectFastestMirrorAsync(IEnumerable<string> mirrorUrls, HttpClient? client = null, TimeSpan? timeout = null, CancellationToken ct = default)
            => Task.FromResult("https://setup.rbxcdn.com");

        public Task<string> ResolveOptimalCdnUrlAsync(CancellationToken ct = default)
            => Task.FromResult("https://setup.rbxcdn.com");
    }
}
