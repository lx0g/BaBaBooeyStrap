using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Launch;

public sealed record LaunchRequest(
    LaunchSettings? LaunchSettings = null,
    RobloxAccount? Account = null,
    LaunchTarget? Target = null,
    string? RawTargetInput = null,
    string? JobId = null,
    bool QuietMode = false,
    bool ForceDisableMultiInstance = false,
    bool SkipDeploymentCheck = false,
    bool SkipBetterMatchmaking = false);

public sealed record LaunchExecutionResult(
    bool Success,
    LaunchResult? LaunchResult,
    int? ProcessId,
    string? ErrorMessage,
    bool WasQueued = false);

public interface ILaunchCoordinator
{
    Task<LaunchExecutionResult> LaunchAsync(LaunchRequest request, CancellationToken ct = default);
}
