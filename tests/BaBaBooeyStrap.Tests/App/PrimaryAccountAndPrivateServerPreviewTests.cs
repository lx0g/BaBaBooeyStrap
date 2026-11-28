using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.ViewModels.Sections;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Tests.App;

public sealed class PrimaryAccountAndPrivateServerPreviewTests : IDisposable
{
    private readonly string _tempDir;

    public PrimaryAccountAndPrivateServerPreviewTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"BBBS_PrimaryPrivateServer_{Guid.NewGuid():N}");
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
    public async Task ShareLinkPreview_UsesPrimaryCookieFirst_AndPersistsOwnerMetadata()
    {
        var paths = new PathProvider(_tempDir);
        var accountStore = new DpapiAccountStore(paths.AccountsFile);
        var targetStore = new JoinTargetStore(paths.TargetsFile);

        var altAccount = new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "AltUser",
            DisplayName = "AltUser",
            UserId = 101,
            Cookie = "alt_cookie",
            IsPrimary = false
        };
        var primaryAccount = new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "MainUser",
            DisplayName = "MainUser",
            UserId = 202,
            Cookie = "primary_cookie",
            IsPrimary = true
        };
        accountStore.SaveAll([altAccount, primaryAccount]);

        var auth = new FakePrivateServerAuthService(validCookie: "primary_cookie");
        using var vm = new AccountsViewModel(
            new Settings(),
            paths,
            accountStore,
            targetStore,
            multiInstanceController: null,
            processSupervisor: null,
            launcher: null,
            new GlobalSettingsManager(paths.RobloxGlobalSettings),
            stateManager: null,
            setLocalizedStatus: (_, _) => { },
            authService: auth);

        // Select the alt account; primary cookie must still be tried first
        vm.SelectedAccountItem = vm.AccountItems.First(a => a.Id == altAccount.Id);
        vm.TargetName = "Friends VIP";
        vm.LaunchTargetInput = "https://www.roblox.com/share?code=abc123server&type=Server";

        for (int i = 0; i < 60 && !vm.HasResolvedGameInfo; i++)
        {
            await Task.Delay(25);
        }

        vm.HasResolvedGameInfo.Should().BeTrue();
        vm.ResolvedGameName.Should().Be("Natural Disaster Survival");
        vm.ResolvedGameThumbnailUrl.Should().Be("https://tr.rbxcdn.com/game-189707.png");
        vm.ResolvedOwnerName.Should().Be("HostOwner (@host_user)");
        vm.ResolvedOwnerAvatarUrl.Should().Be("https://tr.rbxcdn.com/avatar-999.png");
        vm.HasResolvedOwnerAvatar.Should().BeTrue();
        vm.ResolvedGamePlaceIdText.Should().Contain("HostOwner (@host_user)").And.Contain("189707");
        auth.ShareResolveCookiesAttempted.Should().NotBeEmpty();
        auth.ShareResolveCookiesAttempted[0].Should().Be("primary_cookie");

        // Save target and verify owner metadata is persisted
        vm.SaveCurrentJoinTarget().Should().BeTrue();
        var savedTargets = targetStore.LoadAll();
        savedTargets.Should().ContainSingle();
        savedTargets[0].PlaceId.Should().Be(189707L);
        savedTargets[0].ThumbnailUrl.Should().Be("https://tr.rbxcdn.com/game-189707.png");
        savedTargets[0].OwnerUserId.Should().Be(999L);
        savedTargets[0].OwnerName.Should().Be("HostOwner (@host_user)");
        savedTargets[0].OwnerAvatarUrl.Should().Be("https://tr.rbxcdn.com/avatar-999.png");
        savedTargets[0].HasOwnerAvatar.Should().BeTrue();
    }

    [Fact]
    public void TogglePrimaryAccount_And_BatchAfkPreset_EnforcePrimarySemantics()
    {
        var paths = new PathProvider(_tempDir);
        var accountStore = new DpapiAccountStore(paths.AccountsFile);
        var acc1 = new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "MainAcc",
            UserId = 1,
            Cookie = "c1",
            RobloxSettings = RobloxClientSettingsProfile.CreateAfkLowPerfPreset()
        };
        var acc2 = new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "AltAcc",
            UserId = 2,
            Cookie = "c2"
        };
        accountStore.SaveAll([acc1, acc2]);

        using var vm = new AccountsViewModel(
            new Settings(),
            paths,
            accountStore,
            new JoinTargetStore(paths.TargetsFile),
            multiInstanceController: null,
            processSupervisor: null,
            launcher: null,
            new GlobalSettingsManager(paths.RobloxGlobalSettings),
            stateManager: null,
            setLocalizedStatus: (_, _) => { });

        var item1 = vm.AccountItems.First(a => a.Id == acc1.Id);
        var item2 = vm.AccountItems.First(a => a.Id == acc2.Id);

        vm.TogglePrimaryAccount(item1, clearOverrides: true).Should().BeTrue();
        item1.IsPrimary.Should().BeTrue();
        item1.Account.RobloxSettings.Should().BeNull();
        vm.PrimaryAccount?.Id.Should().Be(acc1.Id);

        // Check both accounts and apply batch AFK preset: primary must be skipped
        item1.IsChecked = true;
        item2.IsChecked = true;
        int applied = vm.ApplyBatchAfkPreset();

        applied.Should().Be(1);
        item1.Account.RobloxSettings.Should().BeNull();
        item2.Account.RobloxSettings.Should().NotBeNull();

        // Switching primary to item2 clears item1
        vm.TogglePrimaryAccount(item2).Should().BeTrue();
        item1.IsPrimary.Should().BeFalse();
        item2.IsPrimary.Should().BeTrue();

        // Toggling item2 again clears primary completely
        vm.TogglePrimaryAccount(item2).Should().BeTrue();
        item2.IsPrimary.Should().BeFalse();
        vm.PrimaryAccount.Should().BeNull();
    }

    [Fact]
    public async Task LaunchPrimaryAccount_IgnoresOverrides_AndPassesPrimaryPidToGuard()
    {
        var paths = new PathProvider(_tempDir);
        var accountStore = new DpapiAccountStore(paths.AccountsFile);
        var primary = new RobloxAccount
        {
            Id = Guid.NewGuid(),
            Username = "MainAcc",
            UserId = 1,
            Cookie = "c1",
            IsPrimary = true,
            RobloxSettings = RobloxClientSettingsProfile.CreateAfkLowPerfPreset()
        };
        accountStore.SaveAll([primary]);

        var launcher = new StubLauncher(pid: 7777);
        var guard = new RecordingGuard();

        using var vm = new AccountsViewModel(
            new Settings { MultiInstanceEnabled = false },
            paths,
            accountStore,
            new JoinTargetStore(paths.TargetsFile),
            multiInstanceController: null,
            processSupervisor: null,
            launcher: launcher,
            new GlobalSettingsManager(paths.RobloxGlobalSettings),
            stateManager: null,
            setLocalizedStatus: (_, _) => { },
            globalSettingsGuard: guard);

        vm.LaunchTargetInput = "1818";
        var item = vm.AccountItems.Single();
        int launched = await vm.LaunchAccountsSequentiallyAsync([item]);

        launched.Should().Be(1);
        guard.AppliedProfilesCount.Should().Be(0);
        guard.LastPrimaryPids.Should().ContainSingle().Which.Should().Be(7777);
        guard.LastProtectedPids.Should().BeEmpty();
        guard.LastReadOnlyProtection.Should().BeFalse();
    }

    private sealed class FakePrivateServerAuthService(string validCookie) : IRobloxAuthService
    {
        public List<string> ShareResolveCookiesAttempted { get; } = [];

        public Task<AuthenticatedUser> GetAuthenticatedUserAsync(string cookie, CancellationToken ct = default) =>
            Task.FromResult(new AuthenticatedUser(1, "Stub", "Stub"));

        public Task<string> GenerateAuthTicketAsync(string cookie, CancellationToken ct = default) =>
            Task.FromResult("TICKET");

        public Task<ResolvedShareLink> ResolveShareLinkAsync(string cookie, string shareCode, CancellationToken ct = default)
        {
            ShareResolveCookiesAttempted.Add(cookie);
            if (!string.Equals(cookie, validCookie, StringComparison.Ordinal))
            {
                throw new RobloxApiException(HttpStatusCode.Unauthorized, "Unauthorized");
            }

            return Task.FromResult(new ResolvedShareLink(189707L, "vip_link_code", OwnerUserId: 999L));
        }

        public Task<string?> GetAvatarThumbnailUrlAsync(long userId, string size = "150x150", bool isCircular = true, CancellationToken ct = default) =>
            Task.FromResult<string?>($"https://tr.rbxcdn.com/avatar-{userId}.png");

        public Task<long> ResolveUserIdByUsernameAsync(string username, CancellationToken ct = default) =>
            Task.FromResult(1L);

        public Task<AuthenticatedUser?> GetUserByIdAsync(long userId, CancellationToken ct = default) =>
            Task.FromResult<AuthenticatedUser?>(new AuthenticatedUser(userId, "host_user", "HostOwner"));

        public Task<RobloxUserPresence> GetUserPresenceAsync(string cookie, long userId, CancellationToken ct = default) =>
            Task.FromResult(new RobloxUserPresence(userId, 0, null, null, null, null, null));

        public Task<RobloxGameInfo?> GetGameInfoByPlaceIdAsync(long placeId, CancellationToken ct = default) =>
            Task.FromResult<RobloxGameInfo?>(new RobloxGameInfo(placeId, 65241L, "Natural Disaster Survival", $"https://tr.rbxcdn.com/game-{placeId}.png"));

        public void Dispose() { }
    }

    private sealed class StubLauncher(int pid) : RobloxLauncher
    {
        public override Task<LaunchResult> LaunchAccountAsync(RobloxAccount account, LaunchTarget target, CancellationToken ct = default)
        {
            return Task.FromResult(new LaunchResult(true, "roblox-player:1", target, DateTimeOffset.UtcNow, pid, null));
        }
    }

    private sealed class RecordingGuard : IGlobalSettingsGuard
    {
        public bool IsProtectionActive => false;
        public bool IsPrimaryAccountActive => LastPrimaryPids.Count > 0;
        public IReadOnlyCollection<int> ProtectedPids => LastProtectedPids;
        public int AppliedProfilesCount { get; private set; }
        public List<int> LastProtectedPids { get; } = [];
        public List<int> LastPrimaryPids { get; } = [];
        public bool LastReadOnlyProtection { get; private set; }

        public void RecoverOnStartup() { }
        public Task<IAsyncDisposable> BeginLaunchSessionAsync(CancellationToken ct = default) =>
            Task.FromResult<IAsyncDisposable>(new NoOpAsyncDisposable());
        public void EnsureBackupCaptured() { }
        public void ApplyProfileForLaunch(RobloxClientSettingsProfile profile) => AppliedProfilesCount++;
        public void RestoreOriginalAndProtect(IEnumerable<int> pidsToProtect, bool enableReadOnlyProtection) =>
            RestoreOriginalAndProtect(pidsToProtect, enableReadOnlyProtection, null);
        public void RestoreOriginalAndProtect(IEnumerable<int> pidsToProtect, bool enableReadOnlyProtection, IEnumerable<int>? primaryPids)
        {
            LastProtectedPids.Clear();
            LastProtectedPids.AddRange(pidsToProtect);
            LastPrimaryPids.Clear();
            if (primaryPids != null)
            {
                LastPrimaryPids.AddRange(primaryPids);
            }
            LastReadOnlyProtection = enableReadOnlyProtection;
        }
        public void UpdateOriginalContentFromCurrentFile() { }
        public void RefreshProtectedPids() { }
        public void Dispose() { }

        private sealed class NoOpAsyncDisposable : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
