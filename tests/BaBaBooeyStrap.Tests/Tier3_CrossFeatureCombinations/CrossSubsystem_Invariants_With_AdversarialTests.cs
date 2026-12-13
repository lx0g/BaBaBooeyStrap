using System.Net;
using System.Text.Json;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Discord;
using BaBaBooeyStrap.MultiInstance;
using BaBaBooeyStrap.Tests.Mocks;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Tier3_CrossFeatureCombinations;

[Trait("Tier", "Tier3")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F03")]
public sealed class CrossSubsystem_Invariants_With_AdversarialTests : IClassFixture<MockRobloxEnvironment>
{
    private readonly MockRobloxEnvironment _env;

    public CrossSubsystem_Invariants_With_AdversarialTests(MockRobloxEnvironment env)
    {
        _env = env;
    }

    [Fact]
    public void T3_CrossSubsystem_Adversarial_AbandonedMutexDuringActiveCliLaunch_RecoversSafely()
    {
        using var helper = new ParameterizedMutexTestHelper("T3_Adv_AbandonLaunch");
        helper.SimulateAbandonedMutex();

        using var controller = new WindowsMultiInstanceController(helper.MutexName, helper.EventName);
        var status = controller.Enable();

        status.OwnsMutex.Should().BeTrue();
        status.LastError.Should().BeNull();
        LaunchGate.VerifyLaunchReadiness(controller, multiInstanceEnabled: true).CanLaunch.Should().BeTrue();
    }

    [Fact]
    public async Task T3_CrossSubsystem_Adversarial_ConcurrentNetworkAndNamedPipeDisruptions_RecoversWithoutDeadlock()
    {
        var httpHandler = new MockHttpMessageHandler();
        httpHandler.WhenPost("auth.roblox.com/v1/authentication-ticket")
            .RespondWithStatus(HttpStatusCode.InternalServerError);

        using var httpClient = httpHandler.ToHttpClient();
        using var authService = new RobloxAuthService(httpClient);
        await using var discordClient = new DiscordRpcService(new DiscordRpcOptions
        {
            PipeNameOverride = $"nonexistent-pipe-{Guid.NewGuid():N}",
            DirectPipeConnectTimeout = TimeSpan.FromMilliseconds(200),
            AutoReconnect = false
        });

        var t1 = Task.Run(async () =>
        {
            try
            {
                await authService.GenerateAuthTicketAsync("some_cookie");
            }
            catch (RobloxApiException)
            {
                // Expected failure
            }
        });

        var t2 = Task.Run(async () =>
        {
            bool connected = await discordClient.ConnectAsync();
            connected.Should().BeFalse();
        });

        await Task.WhenAll(t1, t2);
    }

    [Fact]
    public async Task T3_CrossSubsystem_Adversarial_RapidParallelFileSystemMutations_MaintainsJsonIntegrity()
    {
        string settingsPath = Path.Combine(_env.BaBaBooeyStrapPath, "t3_stress_settings.json");
        string ffPath = Path.Combine(_env.BaBaBooeyStrapPath, "t3_stress_flags.json");

        var settingsMgr = new JsonManager<Settings>(settingsPath);
        var ffm = new FastFlagManager(ffPath);

        var tasks = Enumerable.Range(0, 10).Select(i => Task.Run(() =>
        {
            settingsMgr.Prop.AcrylicBackgroundOpacity = (byte)(60 + i * 10);
            settingsMgr.Save();

            ffm.SetFlag($"Flag_{i}", i);
            ffm.Save();
        })).ToArray();

        await Task.WhenAll(tasks);

        Action act1 = () =>
        {
            string json = File.ReadAllText(settingsPath);
            using var doc = JsonDocument.Parse(json);
        };
        act1.Should().NotThrow();

        Action act2 = () =>
        {
            string json = File.ReadAllText(ffPath);
            using var doc = JsonDocument.Parse(json);
        };
        act2.Should().NotThrow();
    }

    [Fact]
    public void T3_CrossSubsystem_Invariants_TestHarnessMockIsolation_PreventsSystemInterference()
    {
        using var helper = new ParameterizedMutexTestHelper("T3_IsolationCheck");

        helper.MutexName.Should().StartWith(@"Local\");
        helper.EventName.Should().StartWith(@"Local\");
        _env.RootPath.Should().StartWith(Path.GetTempPath());
    }

    [Fact]
    public async Task T3_CrossSubsystem_CrossProcessFileLockAcquireAsync_With_JsonManagerSaveAsync_PreservesSettingsIntegrity()
    {
        using var sandbox = new TestSandboxPaths();
        var mgr = new SettingsStore(sandbox.SettingsFile);
        mgr.Prop.ThemePalette = ThemePalette.EmeraldTerminal;
        await mgr.SaveAsync();

        // 1. Holding CrossProcessFileLock.AcquireAsync on SettingsFile serializes SaveAsync until released
        var contenderMgr = new SettingsStore(sandbox.SettingsFile);
        await contenderMgr.LoadAsync(alertFailure: false);
        contenderMgr.Prop.AcrylicBackgroundOpacity = 210;

        Task blockedSaveTask;
        await using (await CrossProcessFileLock.AcquireAsync(sandbox.SettingsFile))
        {
            blockedSaveTask = contenderMgr.SaveAsync();
            await Task.Delay(50);
            blockedSaveTask.IsCompleted.Should().BeFalse("SaveAsync must wait while CrossProcessFileLock.AcquireAsync holds SettingsFile");
        }
        await blockedSaveTask;

        // 2. Concurrent JsonManager<Settings>.SaveAsync workers serialize cleanly via CrossProcessFileLock.AcquireAsync
        var lockTasks = Enumerable.Range(0, 8).Select(async i =>
        {
            var localMgr = new SettingsStore(sandbox.SettingsFile);
            await localMgr.LoadAsync(alertFailure: false);
            localMgr.Prop.AcrylicBackgroundOpacity = (byte)(120 + i);
            await localMgr.SaveAsync();
        }).ToArray();

        await Task.WhenAll(lockTasks);

        var finalMgr = new SettingsStore(sandbox.SettingsFile);
        await finalMgr.LoadAsync(alertFailure: false);
        finalMgr.Prop.SettingsVersion.Should().Be(Settings.CurrentSettingsVersion);
        finalMgr.Prop.ThemePalette.Should().Be(ThemePalette.EmeraldTerminal);
        finalMgr.Prop.AcrylicBackgroundOpacity.Should().BeInRange(120, 127);
        Directory.GetFiles(sandbox.Base, "*.tmp").Should().BeEmpty();
    }
}
