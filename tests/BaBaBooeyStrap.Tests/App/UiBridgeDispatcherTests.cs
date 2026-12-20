using System.Text.Json;
using BaBaBooeyStrap.App.Bridge;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods.Presets;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Integrations.Matchmaking;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;

namespace BaBaBooeyStrap.Tests.App;

[Collection("LocalizationSingleton")]
public sealed class UiBridgeDispatcherTests : IDisposable
{
    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
    }

    private static (MainWindowViewModel Vm, SettingsStore SettingsStore, JsonManager<State> StateMgr, UiBridgeDispatcher Bridge)
        CreateBridgeHarness(TestSandboxPaths sandbox, Func<bool>? needsOnboarding = null, Action? onUiReady = null, Action<string, string, int?, long?, string?>? onCompleteOnboarding = null,
            IRobloxAuthService? authService = null, IRoValraService? roValraService = null, IDpapiAccountStore? accountStore = null)
    {
        var settingsStore = new SettingsStore(sandbox.SettingsFile);
        settingsStore.Load();
        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var timers = new SessionTimerService(notesDirectory: Path.Combine(sandbox.Base, "PlaceNotes"));
        var vm = new MainWindowViewModel(
            settingsStore.Prop,
            accountStore: accountStore,
            paths: sandbox,
            stateManager: stateMgr,
            settingsManager: settingsStore,
            authService: authService,
            roValraService: roValraService,
            sessionTimerService: timers,
            loadSynchronously: false);

        var bridge = new UiBridgeDispatcher(
            vm,
            settingsStore,
            stateMgr,
            sandbox,
            needsOnboardingProvider: needsOnboarding,
            onUiReady: onUiReady,
            onCompleteOnboarding: onCompleteOnboarding);

        return (vm, settingsStore, stateMgr, bridge);
    }

    private static async Task<JsonElement> InvokeAsync(UiBridgeDispatcher bridge, string method, object? parameters = null)
    {
        string requestJson = JsonSerializer.Serialize(new
        {
            id = Guid.NewGuid().ToString("N")[..8],
            method,
            @params = parameters
        });
        string raw = await bridge.HandleMessageAsync(requestJson);
        using var doc = JsonDocument.Parse(raw);
        doc.RootElement.GetProperty("ok").GetBoolean().Should().BeTrue(
            $"RPC '{method}' failed with error: {(doc.RootElement.TryGetProperty("error", out var err) ? err.ToString() : "<none>")}");
        return doc.RootElement.GetProperty("result").Clone();
    }

    [Theory]
    [InlineData(MainWindow.VirtualHostOrigin + "/index.html", true)]
    [InlineData("https://APP.bababooeystrap.local:443/", true)]
    [InlineData(MainWindow.VirtualHostOrigin + ".example.org/", false)]
    [InlineData(MainWindow.VirtualHostOrigin + ":8443/", false)]
    [InlineData("http://app.bababooeystrap.local/", false)]
    [InlineData("about:blank", false)]
    [InlineData(null, false)]
    public void WebUiSource_RequiresExactOrigin(string? source, bool allowed)
    {
        MainWindow.IsWebUiSource(source).Should().Be(allowed);
    }

    [Fact]
    public async Task SavedTargets_ReplacementSyncsFollowedUserAndThumbnail()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox);
        using var viewModel = vm;
        using var dispatcher = bridge;
        var targets = vm.AccountManagement.SavedTargets;
        var target = new SavedJoinTarget { Name = "Friend", TargetInput = "12345" };
        targets.Add(target);

        var synced = new TaskCompletionSource<SavedTargetDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.EventRaised += (_, e) =>
        {
            if (e.Event == "state:sync" && e.Payload is AppStateSnapshotDto state &&
                state.Accounts.SavedTargets.FirstOrDefault(t => t.Id == target.Id) is { } updated)
            {
                synced.TrySetResult(updated);
            }
        };

        target.UserId = 12345;
        target.ThumbnailUrl = "https://example.com/avatar.png";
        targets[targets.IndexOf(target)] = target;

        var snapshot = await synced.Task.WaitAsync(TimeSpan.FromSeconds(5));
        snapshot.UserId.Should().Be(12345);
        snapshot.ThumbnailUrl.Should().Be(target.ThumbnailUrl);
    }

    [Fact]
    public async Task BrowserGames_SaveAndRemovePersistAndUpdateState()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, store, _, bridge) = CreateBridgeHarness(sandbox, authService: new BrowserAuthService());
        using var viewModel = vm;
        using var dispatcher = bridge;
        var result = await InvokeAsync(bridge, "companion.games.save", new { placeId = 1818, name = "  Favorite  " });
        result.GetProperty("saved").GetBoolean().Should().BeTrue();
        result.GetProperty("game").GetProperty("thumbnailUrl").GetString().Should().Be(BrowserAuthService.Thumbnail);
        store.Prop.Companion.SavedBrowserGames.Should().ContainSingle().Which.Name.Should().Be("Favorite");
        var disk = new SettingsStore(sandbox.SettingsFile);
        disk.Load();
        disk.Prop.Companion.SavedBrowserGames.Should().ContainSingle().Which.PlaceId.Should().Be(1818);
        var state = await InvokeAsync(bridge, "app.getState");
        state.GetProperty("companion").GetProperty("savedBrowserGames")[0].GetProperty("name").GetString().Should().Be("Favorite");

        var removed = await InvokeAsync(bridge, "companion.games.remove", new { placeId = 1818 });
        removed.GetProperty("removed").GetBoolean().Should().BeTrue();
        store.Prop.Companion.SavedBrowserGames.Should().BeEmpty();
        disk.Load();
        disk.Prop.Companion.SavedBrowserGames.Should().BeEmpty();
        state = await InvokeAsync(bridge, "app.getState");
        state.GetProperty("companion").GetProperty("savedBrowserGames").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task BrowserGames_ResolveCachesGameInfo()
    {
        using var sandbox = new TestSandboxPaths();
        var auth = new BrowserAuthService();
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, authService: auth);
        using var viewModel = vm;
        using var dispatcher = bridge;
        var result = await InvokeAsync(bridge, "companion.games.resolve", new { placeId = 1818 });
        var info = result.GetProperty("gameInfo");
        info.GetProperty("gameName").GetString().Should().Be("Test Game");
        info.GetProperty("thumbnailUrl").GetString().Should().Be(BrowserAuthService.Thumbnail);
        info.GetProperty("universeId").GetInt64().Should().Be(42);
        await InvokeAsync(bridge, "companion.games.resolve", new { placeId = 1818 });
        auth.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Browser_ReturnsFlagsGameAndCursorAndAppendsDistinctServers()
    {
        using var sandbox = new TestSandboxPaths();
        using var scope = new GlobalPathsScope(sandbox);
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        string flags = Directory.CreateDirectory(Path.Combine(sandbox.Base, "Cache", "Flags")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(flags, "li.png"), Convert.FromBase64String(png));
        var service = new BrowserServerService();
        var (vm, store, _, bridge) = CreateBridgeHarness(sandbox, authService: new BrowserAuthService(), roValraService: service);
        using var viewModel = vm;
        using var dispatcher = bridge;
        vm.Companion.SaveBrowserGame(1818, null, null);

        var result = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818, sortByPing = true });
        service.Query.Should().Be(new ServerBrowserQuery(
            LimitPerPage: CompanionViewModel.ServerBrowserApiPageLimit,
            MaxPages: 1,
            SortByPing: true,
            EnrichRegions: true));
        result.GetProperty("errorCode").ValueKind.Should().Be(JsonValueKind.Null);
        result.GetProperty("servers")[0].GetProperty("countryCode").GetString().Should().Be("LI");
        result.GetProperty("nextCursor").GetString().Should().Be("page2");
        result.GetProperty("gameInfo").GetProperty("gameName").GetString().Should().Be("Test Game");
        result.GetProperty("flagIcons").GetProperty("LI").GetString().Should().Be("data:image/png;base64," + png);
        store.Prop.Companion.SavedBrowserGames.Should().ContainSingle().Which.Name.Should().Be("Test Game");

        await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818, cursor = "page2", append = true });
        service.Query.Should().Be(new ServerBrowserQuery(
            LimitPerPage: CompanionViewModel.ServerBrowserApiPageLimit,
            MaxPages: 1,
            Cursor: "page2",
            EnrichRegions: true));
        vm.Companion.PublicServers.Select(s => s.Id).Should().Equal("first", "second");
    }

    [Fact]
    public async Task Browser_ScansAtMost18ServersPerBatchAndLoadsBufferedOnLoadMore()
    {
        using var sandbox = new TestSandboxPaths();
        using var scope = new GlobalPathsScope(sandbox);
        var service = new PagedBatchServerService(totalServers: 50, pageSize: 25);
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, authService: new BrowserAuthService(), roValraService: service);
        using var viewModel = vm;
        using var dispatcher = bridge;

        var first = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818 });
        first.GetProperty("servers").GetArrayLength().Should().Be(18);
        service.Calls.Should().Be(1);
        service.LastQuery.Should().Be(new ServerBrowserQuery(
            LimitPerPage: CompanionViewModel.ServerBrowserApiPageLimit,
            MaxPages: 1,
            EnrichRegions: true));
        string? cursor1 = first.GetProperty("nextCursor").GetString();
        cursor1.Should().NotBeNullOrWhiteSpace();
        vm.Companion.PublicServers.Count.Should().Be(18);

        var second = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818, cursor = cursor1, append = true });
        second.GetProperty("servers").GetArrayLength().Should().Be(18);
        service.Calls.Should().Be(2);
        service.LastQuery?.Cursor.Should().Be("page2");
        string? cursor2 = second.GetProperty("nextCursor").GetString();
        cursor2.Should().NotBeNullOrWhiteSpace();
        vm.Companion.PublicServers.Count.Should().Be(36);

        var third = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818, cursor = cursor2, append = true });
        third.GetProperty("servers").GetArrayLength().Should().Be(14);
        service.Calls.Should().Be(2, "remaining buffered servers should load without an extra upstream call");
        third.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        vm.Companion.PublicServers.Select(s => s.Id).Should().Equal(Enumerable.Range(1, 50).Select(i => $"srv-{i}"));
    }

    [Fact]
    public async Task Browser_FreshScanClearsPreviousBuffer()
    {
        using var sandbox = new TestSandboxPaths();
        using var scope = new GlobalPathsScope(sandbox);
        var service = new PagedBatchServerService(totalServers: 30, pageSize: 25);
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, authService: new BrowserAuthService(), roValraService: service);
        using var viewModel = vm;
        using var dispatcher = bridge;

        var first = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818 });
        first.GetProperty("servers").GetArrayLength().Should().Be(18);
        first.GetProperty("nextCursor").GetString().Should().NotBeNullOrWhiteSpace();

        var fresh = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818 });
        fresh.GetProperty("servers").GetArrayLength().Should().Be(18);
        service.LastQuery?.Cursor.Should().BeNull();
        vm.Companion.PublicServers.Count.Should().Be(18);
    }

    [Fact]
    public async Task Browser_ForwardsRateLimitError()
    {
        using var sandbox = new TestSandboxPaths();
        using var scope = new GlobalPathsScope(sandbox);
        var service = new BrowserServerService { RateLimited = true };
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, authService: new BrowserAuthService(), roValraService: service);
        using var viewModel = vm;
        using var dispatcher = bridge;

        var result = await InvokeAsync(bridge, "companion.servers.browse", new { placeId = 1818 });

        result.GetProperty("errorCode").GetString().Should().Be("RateLimited");
    }

    private sealed class PagedBatchServerService(int totalServers, int pageSize) : IRoValraService
    {
        public int Calls { get; private set; }
        public ServerBrowserQuery? LastQuery { get; private set; }

        public Task<ServerLocationInfo?> ResolveServerLocationAsync(string ip, CancellationToken ct = default) =>
            Task.FromResult<ServerLocationInfo?>(null);

        public Task<ServerBrowserPage> BrowsePublicServersAsync(
            long placeId, ServerBrowserQuery? query = null, CancellationToken ct = default)
        {
            Calls++;
            LastQuery = query;
            int offset = 0;
            if (!string.IsNullOrWhiteSpace(query?.Cursor) &&
                query.Cursor.StartsWith("page", StringComparison.Ordinal) &&
                int.TryParse(query.Cursor.AsSpan(4), out int pageNumber) &&
                pageNumber >= 2)
            {
                offset = (pageNumber - 1) * pageSize;
            }

            var items = Enumerable.Range(offset + 1, Math.Max(0, Math.Min(pageSize, totalServers - offset)))
                .Select(i => new PublicServerBrowserEntry($"srv-{i}", i % 10 + 1, 20, 25 + i, 60, CountryCode: "US"))
                .ToList();
            string? nextCursor = offset + items.Count < totalServers
                ? $"page{(offset / pageSize) + 2}"
                : null;
            return Task.FromResult(new ServerBrowserPage(items, nextCursor, 1));
        }
    }

    private sealed class BrowserServerService : IRoValraService
    {
        public bool RateLimited { get; init; }
        public ServerBrowserQuery? Query { get; private set; }

        public Task<ServerLocationInfo?> ResolveServerLocationAsync(string ip, CancellationToken ct = default) =>
            Task.FromResult<ServerLocationInfo?>(null);

        public Task<ServerBrowserPage> BrowsePublicServersAsync(
            long placeId, ServerBrowserQuery? query = null, CancellationToken ct = default)
        {
            Query = query;
            if (RateLimited)
                return Task.FromResult(new ServerBrowserPage([], null, 0, ErrorCode: "RateLimited"));
            var first = new PublicServerBrowserEntry("first", 1, 10, 20, 60, CountryCode: "LI");
            return Task.FromResult(query?.Cursor == null
                ? new ServerBrowserPage([first], "page2", 1)
                : new ServerBrowserPage([first with { Id = "FIRST" }, first with { Id = "second" }], null, 1));
        }
    }

    private sealed class BrowserAuthService : IRobloxAuthService
    {
        public const string Thumbnail = "https://example.com/game.png";
        public int Calls { get; private set; }

        public Task<RobloxGameInfo?> GetGameInfoByPlaceIdAsync(long placeId, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<RobloxGameInfo?>(new RobloxGameInfo(placeId, 42, "Test Game", Thumbnail));
        }

        public Task<AuthenticatedUser> GetAuthenticatedUserAsync(string cookie, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GenerateAuthTicketAsync(string cookie, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResolvedShareLink> ResolveShareLinkAsync(string cookie, string shareCode, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> GetAvatarThumbnailUrlAsync(long userId, string size = "150x150", bool isCircular = true, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> ResolveUserIdByUsernameAsync(string username, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RobloxUserPresence> GetUserPresenceAsync(string cookie, long userId, CancellationToken ct = default) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void Hop_RequiresMatchingAccountAndPrefersStableIdentifiers()
    {
        var account = new AccountItem(new RobloxAccount { UserId = 42, Username = "Player" });
        var other = new RunningRobloxInstance(1, 0, 1, Guid.NewGuid(), 99, "Player",
            null, null, false, false, true, null, 0, DateTimeOffset.UtcNow);
        UiBridgeDispatcher.FindHopInstance(null, [other]).Should().BeNull();
        UiBridgeDispatcher.FindHopInstance(account, [other]).Should().BeNull();
        UiBridgeDispatcher.FindHopInstance(account, [other with { AccountId = null }]).Should().BeNull();

        var match = other with { AccountId = account.Id, UserId = 42, IsFocused = false };
        UiBridgeDispatcher.FindHopInstance(account, [other, match]).Should().BeSameAs(match);
        UiBridgeDispatcher.FindHopInstance(account, [match with { AccountId = null }]).Should().NotBeNull();
    }

    [Fact]
    public async Task Undo_OlderPatchOnlyRestoresFieldsThatStillBelongToIt()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, store, _, bridge) = CreateBridgeHarness(sandbox);
        using var viewModel = vm;
        using var dispatcher = bridge;
        var first = await InvokeAsync(bridge, "settings.patch", new
        {
            uiStyle = "LiquidSpatial", themePalette = "SakuraInk"
        });
        await InvokeAsync(bridge, "settings.patch", new { uiStyle = "AtelierEditorial" });
        var undo = await InvokeAsync(bridge, "settings.undo", new { undoId = first.GetProperty("undoId") });
        undo.GetProperty("undone").GetBoolean().Should().BeTrue();
        store.Prop.UiStyle.Should().Be(UiStyle.AtelierEditorial);
        store.Prop.ThemePalette.Should().Be(ThemePalette.ObsidianIndigo);

        var second = await InvokeAsync(bridge, "settings.patch", new { uiStyle = "ObsidianFlow" });
        await InvokeAsync(bridge, "settings.patch", new { uiStyle = "LiquidSpatial" });
        var stale = await InvokeAsync(bridge, "settings.undo", new { undoId = second.GetProperty("undoId") });
        stale.GetProperty("undone").GetBoolean().Should().BeFalse();
        store.Prop.UiStyle.Should().Be(UiStyle.LiquidSpatial);
    }

    [Fact]
    public async Task AppBootstrap_And_UiReady_ReturnFullCatalogsAndSignalReady()
    {
        using var sandbox = new TestSandboxPaths();
        bool readyFired = false;
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, needsOnboarding: () => true, onUiReady: () => readyFired = true);
        using var _1 = vm;
        using var _2 = bridge;

        var bootstrap = await InvokeAsync(bridge, "app.getBootstrap");
        bootstrap.GetProperty("needsOnboarding").GetBoolean().Should().BeTrue();
        bootstrap.GetProperty("appVersion").GetString().Should().NotBeNullOrWhiteSpace();
        bootstrap.GetProperty("state").GetProperty("appearance").GetProperty("uiStyle").GetString().Should().Be("ObsidianFlow");

        var enKeys = bootstrap.GetProperty("enStrings").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        var zhKeys = bootstrap.GetProperty("zhStrings").EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        enKeys.Should().Contain("Str_Ui_Skin_ObsidianFlow");
        zhKeys.Should().BeEquivalentTo(enKeys);

        var readyResult = await InvokeAsync(bridge, "ui:ready");
        readyResult.GetBoolean().Should().BeTrue();
        readyFired.Should().BeTrue();
    }

    [Fact]
    public async Task SettingsPatch_And_Undo_RoundTripSkinsMotionAndReducedMotionSync()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, settingsStore, _, bridge) = CreateBridgeHarness(sandbox);
        using var _1 = vm;
        using var _2 = bridge;

        var patchSkin = await InvokeAsync(bridge, "settings.patch", new
        {
            uiStyle = "LiquidSpatial",
            animationIntensity = "Reduced",
            themePalette = "SakuraInk",
            themeMode = "Dark",
            language = "TraditionalChinese",
            useAcrylicBackground = true,
            acrylicBackgroundOpacity = 148,
            floatingSwitcherBarEnabled = false
        });

        string undoId = patchSkin.GetProperty("undoId").GetString()!;
        undoId.Should().NotBeNullOrWhiteSpace();
        settingsStore.Prop.UiStyle.Should().Be(UiStyle.LiquidSpatial);
        settingsStore.Prop.AnimationIntensity.Should().Be(AnimationIntensity.Reduced);
        settingsStore.Prop.ReducedMotion.Should().BeTrue("Reduced intensity must sync ReducedMotion = true");
        settingsStore.Prop.ThemePalette.Should().Be(ThemePalette.SakuraInk);
        settingsStore.Prop.UseAcrylicBackground.Should().BeTrue();
        settingsStore.Prop.AcrylicBackgroundOpacity.Should().Be(148);
        settingsStore.Prop.FloatingSwitcherBarEnabled.Should().BeFalse();

        // Patching reducedMotion=false must restore non-reduced showcase/kinetic motion
        await InvokeAsync(bridge, "settings.patch", new { reducedMotion = false });
        settingsStore.Prop.ReducedMotion.Should().BeFalse();
        settingsStore.Prop.AnimationIntensity.Should().Be(AnimationIntensity.Showcase);

        // Undo the first multi-field patch restores original ObsidianFlow / Indigo / defaults
        var undoResult = await InvokeAsync(bridge, "settings.undo", new { undoId });
        undoResult.GetProperty("undone").GetBoolean().Should().BeTrue();
        settingsStore.Prop.UiStyle.Should().Be(UiStyle.ObsidianFlow);
        settingsStore.Prop.ThemePalette.Should().Be(ThemePalette.ObsidianIndigo);
        settingsStore.Prop.FloatingSwitcherBarEnabled.Should().BeTrue();
    }

    [Fact]
    public async Task StudioRpc_FastFlagsDiffApplyBatchSnapshotsProfilesAndSounds_WorkEndToEnd()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, settingsStore, _, bridge) = CreateBridgeHarness(sandbox);
        using var _1 = vm;
        using var _2 = bridge;

        var diffRes = await InvokeAsync(bridge, "studio.fastflags.previewDiff", new
        {
            flags = new Dictionary<string, object>
            {
                ["FFlagDebugDisplayFPS"] = true,
                ["DFIntTaskSchedulerTargetFps"] = 144
            }
        });
        diffRes.GetProperty("diffs").GetArrayLength().Should().BeGreaterThanOrEqualTo(2);

        var applyRes = await InvokeAsync(bridge, "studio.fastflags.applyBatch", new
        {
            createSnapshot = true,
            snapshotLabel = "RPC Test Snap",
            useFastFlagManager = true,
            flags = new Dictionary<string, object>
            {
                ["FFlagDebugDisplayFPS"] = true,
                ["DFIntTaskSchedulerTargetFps"] = 144
            }
        });
        applyRes.GetProperty("applied").GetBoolean().Should().BeTrue();
        applyRes.GetProperty("payload").GetProperty("snapshots").GetArrayLength().Should().BeGreaterThanOrEqualTo(1);
        vm.FastFlags.FastFlagManager.Flags["DFIntTaskSchedulerTargetFps"].Should().Be(144L);

        await InvokeAsync(bridge, "studio.profiles.save", new
        {
            id = "rpc-prof-1",
            name = "Competitive",
            placeId = 1818L,
            framerateCap = 240,
            companionHudEnabled = true
        });
        settingsStore.Prop.ExperienceProfiles.Should().ContainSingle(p => p.Id == "rpc-prof-1" && p.Name == "Competitive");

        await InvokeAsync(bridge, "settings.patch", new { selectedSoundPack = "OldJump" });
        settingsStore.Prop.SelectedSoundPack.Should().Be(SoundPackPreset.OldJump);

        await InvokeAsync(bridge, "studio.profiles.delete", new { profileId = "rpc-prof-1" });
        settingsStore.Prop.ExperienceProfiles.Should().BeEmpty();
    }

    [Fact]
    public async Task CompanionTimersAndNotesRpc_ManageLifecycleCleanly()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox);
        using var _1 = vm;
        using var _2 = bridge;

        var afterSw = await InvokeAsync(bridge, "companion.timers.startStopwatch", new { label = "Grind" });
        var timers = afterSw.GetProperty("companion").GetProperty("timers");
        timers.GetArrayLength().Should().Be(1);
        string timerId = timers[0].GetProperty("id").GetString()!;

        var afterPause = await InvokeAsync(bridge, "companion.timers.togglePause", new { timerId });
        afterPause.GetProperty("companion").GetProperty("timers")[0].GetProperty("isPaused").GetBoolean().Should().BeTrue();

        await InvokeAsync(bridge, "companion.timers.startCountdown", new { label = "Boss", seconds = 120 });
        vm.Companion.Timers.Should().HaveCount(2);

        await InvokeAsync(bridge, "companion.timers.remove", new { timerId });
        vm.Companion.Timers.Should().HaveCount(1);

        await InvokeAsync(bridge, "companion.notes.save", new { placeId = 1818L, note = "Focus mid" });
        var noteRes = await InvokeAsync(bridge, "companion.notes.get", new { placeId = 1818L });
        noteRes.GetProperty("note").GetString().Should().Be("Focus mid");
    }

    [Fact]
    public async Task OnboardingComplete_And_ExternalUrlValidation_EnforceContract()
    {
        using var sandbox = new TestSandboxPaths();
        string? capturedSkin = null;
        var (vm, settingsStore, stateMgr, bridge) = CreateBridgeHarness(
            sandbox,
            onCompleteOnboarding: (_, skin, _, _, _) => capturedSkin = skin);
        using var _1 = vm;
        using var _2 = bridge;

        var complete = await InvokeAsync(bridge, "onboarding.complete", new
        {
            language = "English",
            uiStyle = "AtelierEditorial",
            themePalette = "DaylightPaper",
            createDesktopShortcut = false,
            registerProtocols = false,
            multiInstanceEnabled = true,
            runOnStartup = false
        });
        complete.GetProperty("completed").GetBoolean().Should().BeTrue();
        capturedSkin.Should().Be("AtelierEditorial");
        settingsStore.Prop.UiStyle.Should().Be(UiStyle.AtelierEditorial);
        settingsStore.Prop.ThemePalette.Should().Be(ThemePalette.DaylightPaper);

        // Non-HTTPS URLs must be rejected safely without launching any shell process
        (await InvokeAsync(bridge, "system.openExternalUrl", new { url = "http://example.com" })).GetBoolean().Should().BeFalse();
        (await InvokeAsync(bridge, "system.openExternalUrl", new { url = "file:///C:/Windows/win.ini" })).GetBoolean().Should().BeFalse();
        (await InvokeAsync(bridge, "system.openExternalUrl", new { url = "javascript:alert(1)" })).GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void MonochromePalette_ProducesNeutralGrayscaleTokens_WithReadableContrast()
    {
        foreach (var skin in Enum.GetValues<UiStyle>())
        {
            foreach (bool isLight in new[] { false, true })
            {
                var t = UiSkinVisualTokens.Resolve(skin, ThemePalette.Monochrome, isLight);
                (t.AccentColor.R == t.AccentColor.G && t.AccentColor.G == t.AccentColor.B).Should().BeTrue();
                (t.AccentSecondaryColor.R == t.AccentSecondaryColor.G && t.AccentSecondaryColor.G == t.AccentSecondaryColor.B).Should().BeTrue();
                (t.CanvasColor.R == t.CanvasColor.G && t.CanvasColor.G == t.CanvasColor.B).Should().BeTrue();
                (t.SurfaceColor.R == t.SurfaceColor.G && t.SurfaceColor.G == t.SurfaceColor.B).Should().BeTrue();
                t.AccentColor.Should().NotBe(t.InkColor);

                double lum = (0.2126 * t.TextPrimaryColor.R + 0.7152 * t.TextPrimaryColor.G + 0.0722 * t.TextPrimaryColor.B) / 255.0;
                if (isLight)
                    lum.Should().BeLessThan(0.3);
                else
                    lum.Should().BeGreaterThan(0.6);
            }
        }
    }

    [Fact]
    public async Task SettingsPatch_DoesNotClobberCustomFastFlags_And_ValidatesEnumPatches()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, settingsStore, _, bridge) = CreateBridgeHarness(sandbox);
        using var _1 = vm;
        using var _2 = bridge;

        vm.FastFlags.FastFlagManager.SetFlag("FFlagCustomRegressionKeep", true);
        vm.FastFlags.FastFlagManager.Save();

        await InvokeAsync(bridge, "settings.patch", new
        {
            themePalette = "Monochrome",
            defaultWindowTilingMode = "MainAndSide"
        });
        await InvokeAsync(bridge, "studio.mods.setCursor", new { preset = "Classic2006" });

        settingsStore.Prop.ThemePalette.Should().Be(ThemePalette.Monochrome);
        settingsStore.Prop.DefaultWindowTilingMode.Should().Be(WindowTilingMode.MainAndSide);
        vm.Mods.SelectedCursorPreset.Should().Be(CursorPreset.Classic2006);
        vm.FastFlags.FastFlagManager.Flags.Should().ContainKey("FFlagCustomRegressionKeep");
        File.ReadAllText(vm.FastFlags.FastFlagManager.FilePath).Should().Contain("FFlagCustomRegressionKeep");

        await InvokeAsync(bridge, "studio.profiles.save", new
        {
            id = "note-prof-1",
            name = "Grind",
            placeId = 1818L,
            notes = "Keep hop enabled"
        });
        settingsStore.Prop.ExperienceProfiles.Should().ContainSingle(p => p.Id == "note-prof-1" && p.Notes == "Keep hop enabled");

        var catalogFlags = FastFlagPresetCatalog.All.Select(p => p.FlagName).ToList();
        catalogFlags.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task LaunchRpc_And_ProtocolFallback_EnforceTargetAndResetFollowMode()
    {
        using var sandbox = new TestSandboxPaths();
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox);
        using var _1 = vm;
        using var _2 = bridge;

        string? capturedUri = null;
        LaunchTarget? capturedTarget = null;
        vm.AccountManagement.Launch.ProtocolUriLauncher = (uri, target) =>
        {
            capturedUri = uri;
            capturedTarget = target;
            return new LaunchResult(true, uri, target, DateTimeOffset.UtcNow, 12345, null);
        };

        vm.AccountManagement.IsFollowUserTargetMode = true;

        var launchTargetRes = await InvokeAsync(bridge, "launch.target", new
        {
            targetInput = "1818",
            jobId = "",
            followUserMode = false
        });
        launchTargetRes.GetProperty("launched").GetBoolean().Should().BeTrue();
        vm.AccountManagement.IsFollowUserTargetMode.Should().BeFalse();
        capturedUri.Should().Be("roblox://experiences/start?placeId=1818");
        capturedTarget!.Kind.Should().Be(LaunchTargetKind.Standard);

        vm.AccountManagement.LaunchTargetInput = string.Empty;

        var missingAccRes = await InvokeAsync(bridge, "launch.account", new { accountId = "missing" });
        missingAccRes.GetProperty("launched").GetInt32().Should().Be(0);
        missingAccRes.GetProperty("needsTarget").GetBoolean().Should().BeTrue();
        missingAccRes.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();

        var missingBatchRes = await InvokeAsync(bridge, "launch.selectedAccounts");
        missingBatchRes.GetProperty("launched").GetInt32().Should().Be(0);
        missingBatchRes.GetProperty("needsTarget").GetBoolean().Should().BeTrue();
        missingBatchRes.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void MainWindow_OnBridgeEventRaised_FromBackgroundThread_DoesNotThrowCrossThreadException()
    {
        using var sandbox = new TestSandboxPaths();
        Exception? backgroundError = null;

        StaWpfRunner.Run(() =>
        {
            var settingsStore = new SettingsStore(sandbox.SettingsFile);
            settingsStore.Load();
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            var vm = new MainWindowViewModel(
                settingsStore.Prop,
                paths: sandbox,
                stateManager: stateMgr,
                settingsManager: settingsStore,
                loadSynchronously: false);

            var window = new MainWindow(
                vm,
                settingsStore,
                stateMgr,
                paths: sandbox,
                skipWebViewInit: true)
            {
                Width = 960,
                Height = 640,
                Left = -8000,
                Top = -8000,
                ShowActivated = false,
                ShowInTaskbar = false
            };

            try
            {
                window.Show();
                StaWpfRunner.PumpDispatcher();
                window.SetWebViewReadyForTest(true);

                using var done = new ManualResetEventSlim(false);
                var bgThread = new Thread(() =>
                {
                    try
                    {
                        vm.StatusMessage = "Background launch status update";
                        window.Bridge.EmitEvent("hud:snapshot", new { gameName = "CrossThreadTest" });
                    }
                    catch (Exception ex)
                    {
                        backgroundError = ex;
                    }
                    finally
                    {
                        done.Set();
                    }
                })
                {
                    IsBackground = true
                };
                bgThread.Start();
                done.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

                StaWpfRunner.PumpDispatcher();
            }
            finally
            {
                window.ForceClose();
                StaWpfRunner.PumpDispatcher();
            }
        });

        backgroundError.Should().BeNull();
    }

    [Fact]
    public void TryBuildRobloxProtocolJoinUri_EmitsNativeShareLinkAndPreservesLaunchData()
    {
        var shareTarget = new LaunchTarget(LaunchTargetKind.ShareLink, null, ShareCode: "9a4187fc07b6354ba990a1f27109330f");
        BaBaBooeyStrap.App.ViewModels.Accounts.AccountLaunchViewModel.TryBuildRobloxProtocolJoinUri(
            shareTarget, out string shareUri, out string? shareErr).Should().BeTrue();
        shareErr.Should().BeNull();
        shareUri.Should().Be("roblox://navigation/share_links?code=9a4187fc07b6354ba990a1f27109330f&type=Server");

        var stdTarget = new LaunchTarget(LaunchTargetKind.Standard, 9872472334L, JobId: "job-1", LaunchData: "a&b");
        BaBaBooeyStrap.App.ViewModels.Accounts.AccountLaunchViewModel.TryBuildRobloxProtocolJoinUri(
            stdTarget, out string stdUri, out string? stdErr).Should().BeTrue();
        stdErr.Should().BeNull();
        stdUri.Should().Be("roblox://experiences/start?placeId=9872472334&gameInstanceId=job-1&launchData=a%26b");

        var vipTarget = new LaunchTarget(LaunchTargetKind.PrivateServer, 42L, LinkCode: "vip", LaunchData: "x=1");
        BaBaBooeyStrap.App.ViewModels.Accounts.AccountLaunchViewModel.TryBuildRobloxProtocolJoinUri(
            vipTarget, out string vipUri, out string? vipErr).Should().BeTrue();
        vipErr.Should().BeNull();
        vipUri.Should().Be("roblox://experiences/start?placeId=42&linkCode=vip&launchData=x%3D1");
    }

    [Fact]
    public async Task LaunchRpc_AuthRejection_FallsBackForPrimaryAndSoleAccount_ButNotBatchOrAlt()
    {
        using var sandbox = new TestSandboxPaths();
        var settingsStore = new SettingsStore(sandbox.SettingsFile);
        settingsStore.Load();
        var stateMgr = new JsonManager<State>(sandbox.StateFile);
        var launcher = new UnauthorizedAccountLauncher();
        var timers = new SessionTimerService(notesDirectory: Path.Combine(sandbox.Base, "PlaceNotes"));
        var vm = new MainWindowViewModel(
            settingsStore.Prop,
            launcher: launcher,
            paths: sandbox,
            stateManager: stateMgr,
            settingsManager: settingsStore,
            sessionTimerService: timers,
            loadSynchronously: false);
        using var _1 = vm;
        using var bridge = new UiBridgeDispatcher(vm, settingsStore, stateMgr, sandbox);

        string? capturedUri = null;
        vm.AccountManagement.Launch.ProtocolUriLauncher = (uri, target) =>
        {
            capturedUri = uri;
            return new LaunchResult(true, uri, target, DateTimeOffset.UtcNow, 9999, null);
        };

        var primaryAcc = new RobloxAccount { Id = Guid.NewGuid(), Username = "MainUser", UserId = 1, Cookie = "expired-main", IsPrimary = true };
        vm.AccountManagement.AddOrUpdateAccount(primaryAcc);
        vm.AccountManagement.LaunchTargetInput = "https://www.roblox.com/share?code=9a4187fc07b6354ba990a1f27109330f&type=Server";

        // 1. launch.target falls back to native roblox:// share_links URI and marks cookie invalid
        var targetRes = await InvokeAsync(bridge, "launch.target", new
        {
            targetInput = "https://www.roblox.com/share?code=9a4187fc07b6354ba990a1f27109330f&type=Server",
            jobId = "",
            followUserMode = false
        });
        targetRes.GetProperty("launched").GetBoolean().Should().BeTrue();
        targetRes.GetProperty("fallbackUsed").GetBoolean().Should().BeTrue();
        targetRes.GetProperty("warning").GetString().Should().NotBeNullOrWhiteSpace();
        capturedUri.Should().Be("roblox://navigation/share_links?code=9a4187fc07b6354ba990a1f27109330f&type=Server");
        vm.AccountManagement.AccountItems.Single(i => i.Id == primaryAcc.Id).CookieHealth.Should().Be(AccountCookieHealth.Invalid);

        // 2. launch.roblox also falls back cleanly
        capturedUri = null;
        var robloxRes = await InvokeAsync(bridge, "launch.roblox");
        robloxRes.GetProperty("launched").GetBoolean().Should().BeTrue();
        robloxRes.GetProperty("fallbackUsed").GetBoolean().Should().BeTrue();
        capturedUri.Should().Be("roblox://navigation/share_links?code=9a4187fc07b6354ba990a1f27109330f&type=Server");

        // 3. launch.account on primary account falls back cleanly
        capturedUri = null;
        var primaryAccRes = await InvokeAsync(bridge, "launch.account", new { accountId = primaryAcc.Id });
        primaryAccRes.GetProperty("launched").GetInt32().Should().Be(1);
        primaryAccRes.GetProperty("fallbackUsed").GetBoolean().Should().BeTrue();
        capturedUri.Should().Be("roblox://navigation/share_links?code=9a4187fc07b6354ba990a1f27109330f&type=Server");

        // 4. Add second (alt) account -> explicit alt launch and batch launch must NOT fall back
        var altAcc = new RobloxAccount { Id = Guid.NewGuid(), Username = "AltUser", UserId = 2, Cookie = "expired-alt", IsPrimary = false };
        vm.AccountManagement.AddOrUpdateAccount(altAcc);
        capturedUri = null;

        var altRes = await InvokeAsync(bridge, "launch.account", new { accountId = altAcc.Id });
        altRes.GetProperty("launched").GetInt32().Should().Be(0);
        altRes.GetProperty("fallbackUsed").GetBoolean().Should().BeFalse();
        altRes.GetProperty("error").GetString().Should().Contain("AltUser");
        capturedUri.Should().BeNull();

        var batchRes = await InvokeAsync(bridge, "launch.selectedAccounts", new { accountIds = new[] { primaryAcc.Id, altAcc.Id } });
        batchRes.GetProperty("launched").GetInt32().Should().Be(0);
        batchRes.GetProperty("fallbackUsed").GetBoolean().Should().BeFalse();
        batchRes.GetProperty("error").GetString().Should().NotBeNullOrWhiteSpace();
        capturedUri.Should().BeNull();
    }

    [Fact]
    public async Task Accounts_MoveReordersPersistsAndPreservesSelection()
    {
        using var sandbox = new TestSandboxPaths();
        var accountStore = new DpapiAccountStore(sandbox.AccountsFile);
        var (vm, _, _, bridge) = CreateBridgeHarness(sandbox, accountStore: accountStore);
        using var viewModel = vm;
        using var dispatcher = bridge;

        var first = new RobloxAccount { Id = Guid.NewGuid(), Username = "First", UserId = 101, IsPrimary = true };
        var second = new RobloxAccount { Id = Guid.NewGuid(), Username = "Second", UserId = 102 };
        var third = new RobloxAccount { Id = Guid.NewGuid(), Username = "Third", UserId = 103 };
        vm.AccountManagement.AddOrUpdateAccount(first);
        vm.AccountManagement.AddOrUpdateAccount(second);
        vm.AccountManagement.AddOrUpdateAccount(third);
        vm.AccountManagement.SelectedAccountItem = vm.AccountManagement.AccountItems[0];

        var movedUp = await InvokeAsync(bridge, "accounts.move", new { accountId = third.Id, delta = -1 });
        movedUp.GetProperty("accounts").GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("username").GetString())
            .Should().Equal("First", "Third", "Second");
        vm.AccountManagement.SelectedAccountItem?.Id.Should().Be(first.Id);

        var diskOrder = new DpapiAccountStore(sandbox.AccountsFile).LoadAll();
        diskOrder.Select(a => a.Username).Should().Equal("First", "Third", "Second");

        // Boundary move is a no-op
        var unchanged = await InvokeAsync(bridge, "accounts.move", new { accountId = first.Id, delta = -1 });
        unchanged.GetProperty("accounts").GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("username").GetString())
            .Should().Equal("First", "Third", "Second");

        var movedDown = await InvokeAsync(bridge, "accounts.move", new { accountId = first.Id, delta = 1 });
        movedDown.GetProperty("accounts").GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("username").GetString())
            .Should().Equal("Third", "First", "Second");
        new DpapiAccountStore(sandbox.AccountsFile).LoadAll()
            .Select(a => a.Username)
            .Should().Equal("Third", "First", "Second");
    }

    private sealed class UnauthorizedAccountLauncher : BaBaBooeyStrap.Core.Launch.IRobloxLauncher
    {
        public Task<LaunchResult> LaunchPlayerAsync(LaunchSettings settings, CancellationToken ct = default)
            => Task.FromResult(new LaunchResult(true, settings.RobloxLaunchArgs, new LaunchTarget(LaunchTargetKind.Standard, null), DateTimeOffset.UtcNow, 4242, null));

        public Task<LaunchResult> LaunchAccountAsync(RobloxAccount account, LaunchTarget target, CancellationToken ct = default)
            => Task.FromResult(new LaunchResult(false, string.Empty, target, DateTimeOffset.UtcNow, null, "Failed to generate auth ticket: Unauthorized", System.Net.HttpStatusCode.Unauthorized));
    }
}
