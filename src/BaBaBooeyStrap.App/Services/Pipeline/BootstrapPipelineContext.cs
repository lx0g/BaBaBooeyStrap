using BaBaBooeyStrap.Bootstrapper.Deployment.Models;
using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.App.Services.Pipeline;

public enum ChannelChangeDecision
{
    SwitchToChannel,
    KeepCurrentAndIgnore
}

public sealed record ChannelChangePromptRequest(
    string CurrentChannel,
    string TargetChannel,
    bool IsChannelRestrictedFallback);

public sealed class BootstrapPipelineContext
{
    public BootstrapPipelineContext(
        LaunchSettings launchSettings,
        Settings appSettings,
        bool isStudio,
        IProgress<PackageDownloadProgress>? progress = null,
        Action<string>? statusCallback = null,
        Func<ChannelChangePromptRequest, CancellationToken, Task<ChannelChangeDecision>>? channelChangePromptAsync = null)
    {
        LaunchSettings = launchSettings ?? throw new ArgumentNullException(nameof(launchSettings));
        AppSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        IsStudio = isStudio;
        Progress = progress;
        StatusCallback = statusCallback;
        ChannelChangePromptAsync = channelChangePromptAsync;
        Channel = appSettings.Channel;
    }

    public LaunchSettings LaunchSettings { get; }
    public Settings AppSettings { get; }
    public ExperienceProfile? ExperienceProfile { get; init; }
    public IReadOnlyCollection<int> ActiveRobloxPids { get; init; } = [];
    public bool DeferModsUntilLaunch { get; init; }
    public bool IsStudio { get; }
    public IProgress<PackageDownloadProgress>? Progress { get; }
    public Action<string>? StatusCallback { get; }
    public Func<ChannelChangePromptRequest, CancellationToken, Task<ChannelChangeDecision>>? ChannelChangePromptAsync { get; }

    public bool IsTestMode => LaunchSettings.TestModeFlag.Active;
    public string? RequestedChannel { get; set; }
    public string? ExistingVersionGuid { get; set; }
    public string? ResolvedVersionGuid { get; set; }
    public string? LatestVersion { get; set; }
    public string? CdnBaseUrl { get; set; }
    public IReadOnlyList<string>? CdnMirrors { get; set; }
    public string Channel { get; set; }
    public bool RequiresDownload { get; set; }
    public string TargetVersionDirectory { get; set; } = string.Empty;
    public string? FailureReason { get; set; }
    public Exception? FailureException { get; set; }

    public void ReportStatus(string message) => StatusCallback?.Invoke(message);
}
