using System.Text.Json;
using System.Text.Json.Serialization;

namespace BaBaBooeyStrap.App.Bridge;

public static class UiBridgeJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() }
    };
}

public sealed class RpcRequest
{
    public string Id { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public JsonElement? Params { get; set; }
}

public sealed class RpcResponse
{
    public string Type { get; set; } = "response";
    public string Id { get; set; } = string.Empty;
    public bool Ok { get; set; }
    public object? Result { get; set; }
    public string? Error { get; set; }
}

public sealed class RpcEvent
{
    public string Type { get; set; } = "event";
    public string Event { get; set; } = string.Empty;
    public object? Payload { get; set; }
}

public sealed class AppBootstrapDto
{
    public AppStateSnapshotDto State { get; set; } = new();
    public Dictionary<string, string> Strings { get; set; } = new();
    public Dictionary<string, string> EnStrings { get; set; } = new();
    public Dictionary<string, string> ZhStrings { get; set; } = new();
    public bool NeedsOnboarding { get; set; }
    public string AppVersion { get; set; } = "2.1.10";
    public string RuntimeInfo { get; set; } = string.Empty;
    public UiPathsDto Paths { get; set; } = new();
    public List<MonitorDto> Monitors { get; set; } = [];
    public List<string> GlobalMirrors { get; set; } = [];
    public List<string> CustomThemes { get; set; } = [];
    public string? ActiveTheme { get; set; }
}

public sealed class UiPathsDto
{
    public string Base { get; set; } = string.Empty;
    public string Versions { get; set; } = string.Empty;
    public string Logs { get; set; } = string.Empty;
    public string Modifications { get; set; } = string.Empty;
}

public sealed class MonitorDto
{
    public string DeviceName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsPrimary { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}

public sealed class AppStateSnapshotDto
{
    public AppearanceStateDto Appearance { get; set; } = new();
    public BehaviourStateDto Behaviour { get; set; } = new();
    public ChannelStateDto Channel { get; set; } = new();
    public GlobalRobloxStateDto GlobalRoblox { get; set; } = new();
    public IntegrationsStateDto Integrations { get; set; } = new();
    public MultiInstanceStateDto MultiInstance { get; set; } = new();
    public AccountsOverviewDto Accounts { get; set; } = new();
    public StudioOverviewDto Studio { get; set; } = new();
    public CompanionStateDto Companion { get; set; } = new();
    public StatusDto Status { get; set; } = new();
}

public sealed class AppearanceStateDto
{
    public string UiStyle { get; set; } = "ObsidianFlow";
    public string AnimationIntensity { get; set; } = "Showcase";
    public string ThemeMode { get; set; } = "System";
    public string ResolvedTheme { get; set; } = "Dark";
    public string ThemePalette { get; set; } = "ObsidianIndigo";
    public string Language { get; set; } = "Auto";
    public string ResolvedLanguageTag { get; set; } = "en-US";
    public bool UseAcrylicBackground { get; set; }
    public int AcrylicBackgroundOpacity { get; set; } = 165;
    public bool ReducedMotion { get; set; }
    public string BootstrapperStyle { get; set; } = "FluentAeroDialog";
    public string BootstrapperTitle { get; set; } = "BaBaBooeyStrap";
    public string BootstrapperIcon { get; set; } = "IconBloxstrap";
    public string BootstrapperIconCustomLocation { get; set; } = string.Empty;
    public string RobloxIcon { get; set; } = "IconDefault";
    public string RobloxTitle { get; set; } = "Roblox";
    public string RobloxIconCustomLocation { get; set; } = string.Empty;
    public string? CustomThemeName { get; set; }
    public bool ShowLauncherTrayIcon { get; set; } = true;
    public bool MinimizeToTray { get; set; } = true;
}

public sealed class BehaviourStateDto
{
    public bool CheckForUpdates { get; set; } = true;
    public bool CheckForAppUpdates { get; set; } = true;
    public bool RunOnStartup { get; set; }
    public bool BackgroundUpdatesEnabled { get; set; }
    public bool ConfirmLaunches { get; set; } = true;
    public bool ForceReinstall { get; set; }
    public bool WpfSoftwareRender { get; set; }
    public bool DeveloperMode { get; set; }
    public bool DebugDisableVersionPackageCleanup { get; set; }
    public string CleanerOptions { get; set; } = "TwoWeeks";
    public bool CleanRobloxCache { get; set; } = true;
    public bool CleanRobloxStudioCache { get; set; } = true;
    public bool CleanRobloxLogs { get; set; } = true;
    public bool CleanBaBaBooeyStrapLogs { get; set; } = true;
    public bool CleanRobloxCrashDumps { get; set; }
    public string CleanerStatusText { get; set; } = string.Empty;
    public bool IsCleaning { get; set; }
    public string AppUpdateStatusText { get; set; } = string.Empty;
    public bool IsCheckingAppUpdate { get; set; }
    public List<string> LiveLogs { get; set; } = [];
}

public sealed class ChannelStateDto
{
    public string Channel { get; set; } = "production";
    public string ChannelChangeMode { get; set; } = "ForceSwitch";
    public string RobloxDomain { get; set; } = "roblox.com";
    public string Locale { get; set; } = "nil";
    public bool ForceRobloxLanguage { get; set; }
    public string EffectiveLocalePreview { get; set; } = "auto";
    public string InstalledPlayerVersion { get; set; } = string.Empty;
    public string CdnTestResult { get; set; } = string.Empty;
    public bool IsTestingCdn { get; set; }
}

public sealed class GlobalRobloxStateDto
{
    public int FramerateCap { get; set; }
    public bool ReadOnlyLocked { get; set; }
    public float MouseSensitivity { get; set; } = 1.0f;
    public int SavedQualityLevel { get; set; }
    public bool VrEnabled { get; set; }
    public float PreferredTransparency { get; set; } = 1.0f;
    public bool ReducedMotion { get; set; }
    public int PreferredTextSize { get; set; }
}

public sealed class IntegrationsStateDto
{
    public bool EnableWindowManipulation { get; set; }
    public bool FakeBorderlessFullscreen { get; set; }
    public bool EnableActivityTracking { get; set; } = true;
    public bool UseDiscordRichPresence { get; set; } = true;
    public string DiscordClientId { get; set; } = string.Empty;
    public string RichPresenceStatusDisplayType { get; set; } = "Name";
    public bool HideRpcButtons { get; set; } = true;
    public bool ShowAccountOnRichPresence { get; set; }
    public bool ShowServerDetails { get; set; } = true;
    public bool EnableBetterMatchmaking { get; set; }
    public bool EnableBetterMatchmakingRandomization { get; set; }
    public List<CustomIntegrationDto> CustomIntegrations { get; set; } = [];
}

public sealed class CustomIntegrationDto
{
    public string Name { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string LaunchArgs { get; set; } = string.Empty;
    public int Delay { get; set; }
    public bool PreLaunch { get; set; }
    public bool AutoClose { get; set; }
}

public sealed class MultiInstanceStateDto
{
    public bool MultiInstanceEnabled { get; set; } = true;
    public int MultiInstanceLaunchDelayMs { get; set; } = 1500;
    public bool OwnsMutex { get; set; }
    public bool WaitingForMutex { get; set; }
    public string MutexBadgeText { get; set; } = string.Empty;
    public bool IsProtocolRegistered { get; set; }
    public string ProtocolStatusText { get; set; } = string.Empty;
    public string RunningPidsText { get; set; } = string.Empty;
    public bool RestoreAccountWindowBounds { get; set; } = true;
    public bool AutoTagMultiInstanceWindowTitle { get; set; } = true;
    public string MultiInstanceWindowTitleTemplate { get; set; } = string.Empty;
    public bool EnableQuickSwitcherHotkey { get; set; } = true;
    public string QuickSwitcherHotkey { get; set; } = string.Empty;
    public bool EnableCycleWindowHotkey { get; set; } = true;
    public string CycleWindowHotkey { get; set; } = string.Empty;
    public bool EnableCyclePreviousWindowHotkey { get; set; } = true;
    public string CyclePreviousWindowHotkey { get; set; } = string.Empty;
    public bool EnableDirectSlotHotkeys { get; set; } = true;
    public string DirectSlotHotkeyModifier { get; set; } = "Ctrl+Alt";
    public bool EnableWindowSwitchHighlight { get; set; } = true;
    public bool FloatingSwitcherBarEnabled { get; set; } = true;
    public bool FloatingSwitcherBarAutoShow { get; set; } = true;
    public string DefaultWindowTilingMode { get; set; } = "SingleMonitorGrid";
    public string? PreferredTilingMonitorDevice { get; set; }
    public string? MainSidePrimaryMonitorDevice { get; set; }
    public string? MainSideSecondaryMonitorDevice { get; set; }
    public List<RunningInstanceDto> RunningInstances { get; set; } = [];
}

public sealed class RunningInstanceDto
{
    public int ProcessId { get; set; }
    public string WindowHandleHex { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? AccountUsername { get; set; }
    public int? SlotIndex { get; set; }
    public int MonitorIndex { get; set; }
    public bool IsMinimized { get; set; }
    public bool IsFocused { get; set; }
    public bool IsMuted { get; set; }
}

public sealed class AccountsOverviewDto
{
    public bool IsLaunching { get; set; }
    public bool IsVerifyingCookies { get; set; }
    public Guid? PrimaryAccountId { get; set; }
    public Guid? SelectedAccountId { get; set; }
    public bool IsFollowUserTargetMode { get; set; }
    public string TargetName { get; set; } = string.Empty;
    public string LaunchTargetInput { get; set; } = string.Empty;
    public string LaunchJobId { get; set; } = string.Empty;
    public string ResolvedGameName { get; set; } = string.Empty;
    public string ResolvedGamePlaceIdText { get; set; } = string.Empty;
    public string? ResolvedGameThumbnailUrl { get; set; }
    public string? ResolvedOwnerAvatarUrl { get; set; }
    public string ResolvedOwnerName { get; set; } = string.Empty;
    public string ActivityLogText { get; set; } = string.Empty;
    public List<AccountDto> Items { get; set; } = [];
    public List<SavedTargetDto> SavedTargets { get; set; } = [];
}

public sealed class AccountDto
{
    public Guid Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public long UserId { get; set; }
    public bool IsPrimary { get; set; }
    public bool IsChecked { get; set; }
    public string Notes { get; set; } = string.Empty;
    public string? AvatarUrl { get; set; }
    public string AvatarInitial { get; set; } = "?";
    public string SettingsSummary { get; set; } = string.Empty;
    public string CookieHealth { get; set; } = "Unknown";
    public string RunState { get; set; } = "NotRunning";
    public int? RunningProcessId { get; set; }
    public int? RunningSlotIndex { get; set; }
    public string? LastLaunchedAt { get; set; }
}

public sealed class SavedTargetDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string TargetInput { get; set; } = string.Empty;
    public string? JobId { get; set; }
    public long? PlaceId { get; set; }
    public long? UserId { get; set; }
    public string? GameName { get; set; }
    public string? ThumbnailUrl { get; set; }
}

public sealed class StudioOverviewDto
{
    public bool UseFastFlagManager { get; set; } = true;
    public int FastFlagCount { get; set; }
    public int ActiveModFileCount { get; set; }
    public string CurrentFontStatus { get; set; } = string.Empty;
    public string SelectedCursorPreset { get; set; } = "Default";
    public bool HasCustomDeathSound { get; set; }
    public bool OldAvatarBackgroundEnabled { get; set; }
    public string? ActiveDefaultProfileId { get; set; }
    public string SelectedSoundPack { get; set; } = "Default";
    public string ModConflictsSummary { get; set; } = string.Empty;
    public List<ExperienceProfileDto> ExperienceProfiles { get; set; } = [];
    public List<ModPackDto> ModPacks { get; set; } = [];
    public List<ModConflictDto> ModConflicts { get; set; } = [];
    public List<SoundPackDto> SoundPacks { get; set; } = [];
    public List<FastFlagPresetDto> FastFlagPresets { get; set; } = [];
    public List<FastFlagSnapshotDto> Snapshots { get; set; } = [];
}

public sealed class ExperienceProfileDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long? PlaceId { get; set; }
    public long? UniverseId { get; set; }
    public bool Enabled { get; set; } = true;
    public int? FramerateCap { get; set; }
    public int? GraphicsQualityLevel { get; set; }
    public string? WindowTilingMode { get; set; }
    public string? CompanionHudCorner { get; set; }
    public bool? CompanionHudEnabled { get; set; }
    public bool? AutoMuteBackground { get; set; }
    public Dictionary<string, string> FastFlagOverrides { get; set; } = new();
    public string Notes { get; set; } = string.Empty;
}

public sealed class ModPackDto
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Priority { get; set; }
    public bool Enabled { get; set; }
    public string? Description { get; set; }
    public int FileCount { get; set; }
}

public sealed class ModConflictDto
{
    public string RelativePath { get; set; } = string.Empty;
    public string WinningPackName { get; set; } = string.Empty;
    public List<string> OverriddenPackNames { get; set; } = [];
    public bool IsIdenticalHash { get; set; }
}

public sealed class SoundPackDto
{
    public string Preset { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool HasPreview { get; set; }
}

public sealed class FastFlagPresetDto
{
    public string Id { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string CategoryLabel { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string FlagName { get; set; } = string.Empty;
    public string ValueType { get; set; } = string.Empty;
    public string DefaultValue { get; set; } = string.Empty;
    public string? MutualExclusionGroup { get; set; }
    public string SafetyLevel { get; set; } = "AllowlistSafe";
    public string SafetyLevelLabel { get; set; } = string.Empty;
}

public sealed class CustomSettingOverrideDto
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class AccountSettingsProfileDto
{
    public int? MasterVolumePercent { get; set; }
    public int? QualityLevel { get; set; }
    public int? FramerateCap { get; set; }
    public bool? Fullscreen { get; set; }
    public List<CustomSettingOverrideDto> CustomOverrides { get; set; } = [];
}

public sealed class FastFlagEntryDto
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string RawType { get; set; } = "string";
    public string SafetyLevel { get; set; } = "AllowlistSafe";
    public string ExpectedType { get; set; } = string.Empty;
    public string AdvisoryNote { get; set; } = string.Empty;
}

public sealed class FastFlagDiffDto
{
    public string Kind { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
}

public sealed class FastFlagSnapshotDto
{
    public string SnapshotId { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string CreatedAtUtc { get; set; } = string.Empty;
    public int FlagCount { get; set; }
}

public sealed class FastFlagWorkspacePayload
{
    public bool UseFastFlagManager { get; set; }
    public List<FastFlagEntryDto> Entries { get; set; } = [];
    public List<FastFlagPresetDto> Presets { get; set; } = [];
    public List<FastFlagSnapshotDto> Snapshots { get; set; } = [];
    public string RawJson { get; set; } = "{}";
}

public sealed class CompanionStateDto
{
    public bool ComplianceAcknowledged { get; set; }
    public bool HudEnabled { get; set; }
    public string HudHotkey { get; set; } = string.Empty;
    public string CommandBarHotkey { get; set; } = string.Empty;
    public double HudOpacity { get; set; } = 0.88;
    public string HudCorner { get; set; } = "TopRight";
    public bool AutoMuteBackgroundInstances { get; set; }
    public string ActiveInstancePriority { get; set; } = "Normal";
    public bool BackgroundInstanceEcoQoS { get; set; }
    public bool AutoBorderlessOnLaunch { get; set; }
    public CompanionHudSnapshotDto Snapshot { get; set; } = new();
    public List<SessionTimerDto> Timers { get; set; } = [];
    public List<SessionHistoryDto> RecentSessions { get; set; } = [];
    public List<SavedBrowserGameDto> SavedBrowserGames { get; set; } = [];
    public List<PublicServerDto> PublicServers { get; set; } = [];
    public bool IsLoadingServers { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
}

public sealed class CompanionHudSnapshotDto
{
    public long? PlaceId { get; set; }
    public string? GameName { get; set; }
    public string? JobId { get; set; }
    public string? ServerRegion { get; set; }
    public int? EstimatedPingMs { get; set; }
    public string? ServerUptime { get; set; }
    public string SessionDuration { get; set; } = "00:00:00";
    public string? AccountSlot { get; set; }
    public bool IsAutoMuted { get; set; }
    public bool IsEcoQoS { get; set; }
}

public sealed class SessionTimerDto
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public bool IsPaused { get; set; }
    public string Remaining { get; set; } = "00:00:00";
    public string Elapsed { get; set; } = "00:00:00";
}

public sealed class SessionHistoryDto
{
    public string SessionId { get; set; } = string.Empty;
    public long PlaceId { get; set; }
    public string? GameName { get; set; }
    public string? JobId { get; set; }
    public string? ServerRegion { get; set; }
    public int? EstimatedPingMs { get; set; }
    public string? AccountUsername { get; set; }
    public string StartedAtUtc { get; set; } = string.Empty;
    public string? EndedAtUtc { get; set; }
    public string? Duration { get; set; }
}

public sealed class SavedBrowserGameDto
{
    public long PlaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ThumbnailUrl { get; set; }
}

public sealed class BrowserGameInfoDto
{
    public long PlaceId { get; set; }
    public long UniverseId { get; set; }
    public string GameName { get; set; } = string.Empty;
    public string? ThumbnailUrl { get; set; }
}

public sealed class PublicServerDto
{
    public string? CountryCode { get; set; }
    public string JobId { get; set; } = string.Empty;
    public int Playing { get; set; }
    public int MaxPlayers { get; set; }
    public int? PingMs { get; set; }
    public double? Fps { get; set; }
    public string? Region { get; set; }
}

public sealed class StatusDto
{
    public string Message { get; set; } = string.Empty;
    public bool HasUnsavedChanges { get; set; }
    public string SelectedWorkspace { get; set; } = "Home";
}

public sealed class PatchSettingsResult
{
    public string? UndoId { get; set; }
    public string SummaryKey { get; set; } = "Str_Ui_ToastSaved";
    public AppStateSnapshotDto State { get; set; } = new();
}
