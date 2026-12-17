using BaBaBooeyStrap.Core.Launch;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Models;

public class LaunchFlag
{
    public bool Active { get; set; }
    public string? Data { get; set; }
    public string Identifiers { get; }

    public LaunchFlag(string identifiers)
    {
        Identifiers = identifiers;
    }
}

public class LaunchSettings
{
    public LaunchFlag MenuFlag { get; } = new("preferences,menu,settings");
    public LaunchFlag WatcherFlag { get; } = new("watcher");
    public LaunchFlag BackgroundUpdaterFlag { get; } = new("backgroundupdater");
    public LaunchFlag QuietFlag { get; } = new("quiet");
    public LaunchFlag InstallFlag { get; } = new("install");
    public LaunchFlag UninstallFlag { get; } = new("uninstall");
    public LaunchFlag NoLaunchFlag { get; } = new("nolaunch");
    public LaunchFlag TestModeFlag { get; } = new("testmode");
    public LaunchFlag NoGPUFlag { get; } = new("nogpu");
    public LaunchFlag UpgradeFlag { get; } = new("upgrade");
    public LaunchFlag PlayerFlag { get; } = new("player");
    public LaunchFlag StudioFlag { get; } = new("studio");
    public LaunchFlag VersionFlag { get; } = new("version");
    public LaunchFlag ChannelFlag { get; } = new("channel");
    public LaunchFlag ForceFlag { get; } = new("force");
    public LaunchFlag HoldFlag { get; } = new("hold");
    public LaunchFlag AccountFlag { get; } = new("account");
    public LaunchFlag TargetFlag { get; } = new("target,placeid,place-id");
    public LaunchFlag JobIdFlag { get; } = new("jobid,job-id");
    public LaunchFlag NoHoldFlag { get; } = new("nohold,no-hold");
    public LaunchFlag DetachFlag { get; } = new("detach");

    public LaunchMode RobloxLaunchMode { get; set; } = LaunchMode.None;
    public string RobloxLaunchArgs { get; set; } = string.Empty;
    public string[] Args { get; private set; } = [];

    public bool BypassUpdateCheck => UninstallFlag.Active || WatcherFlag.Active;

    public LaunchSettings() { }

    public LaunchSettings(string[] args)
    {
        Args = args ?? [];
        ParseArgs(Args);
    }

    private static bool IsPlayerArgument(string token) =>
        token.StartsWith("roblox:", StringComparison.OrdinalIgnoreCase) ||
        token.StartsWith("roblox-player:", StringComparison.OrdinalIgnoreCase) ||
        LaunchTargetParser.IsTrustedWebLink(token);

    private void ParseArgs(string[] args)
    {
        if (args.Length == 0) return;

        var flagMap = new Dictionary<string, LaunchFlag>(StringComparer.OrdinalIgnoreCase);
        RegisterFlag(flagMap, MenuFlag);
        RegisterFlag(flagMap, WatcherFlag);
        RegisterFlag(flagMap, BackgroundUpdaterFlag);
        RegisterFlag(flagMap, QuietFlag);
        RegisterFlag(flagMap, InstallFlag);
        RegisterFlag(flagMap, UninstallFlag);
        RegisterFlag(flagMap, NoLaunchFlag);
        RegisterFlag(flagMap, TestModeFlag);
        RegisterFlag(flagMap, NoGPUFlag);
        RegisterFlag(flagMap, UpgradeFlag);
        RegisterFlag(flagMap, PlayerFlag);
        RegisterFlag(flagMap, StudioFlag);
        RegisterFlag(flagMap, VersionFlag);
        RegisterFlag(flagMap, ChannelFlag);
        RegisterFlag(flagMap, ForceFlag);
        RegisterFlag(flagMap, HoldFlag);
        RegisterFlag(flagMap, AccountFlag);
        RegisterFlag(flagMap, TargetFlag);
        RegisterFlag(flagMap, JobIdFlag);
        RegisterFlag(flagMap, NoHoldFlag);
        RegisterFlag(flagMap, DetachFlag);

        int start = 0;
        string first = args[0];
        if (IsPlayerArgument(first))
        {
            RobloxLaunchMode = LaunchMode.Player;
            RobloxLaunchArgs = first;
            start = 1;
        }
        else if (first.StartsWith("roblox-studio-auth:", StringComparison.OrdinalIgnoreCase))
        {
            RobloxLaunchMode = LaunchMode.StudioAuth;
            RobloxLaunchArgs = first;
            start = 1;
        }
        else if (first.StartsWith("roblox-studio:", StringComparison.OrdinalIgnoreCase))
        {
            RobloxLaunchMode = LaunchMode.Studio;
            RobloxLaunchArgs = first;
            start = 1;
        }
        else if (first.StartsWith("version-", StringComparison.OrdinalIgnoreCase))
        {
            VersionFlag.Active = true;
            VersionFlag.Data = first;
            start = 1;
        }

        for (int i = start; i < args.Length; i++)
        {
            string token = args[i];
            if (string.IsNullOrEmpty(token)) continue;

            if (!token.StartsWith('-'))
            {
                if (IsPlayerArgument(token) &&
                    RobloxLaunchMode == LaunchMode.None &&
                    string.IsNullOrEmpty(RobloxLaunchArgs))
                {
                    RobloxLaunchMode = LaunchMode.Player;
                    RobloxLaunchArgs = token;
                }
                else if (token.StartsWith("roblox-studio-auth:", StringComparison.OrdinalIgnoreCase) &&
                         RobloxLaunchMode == LaunchMode.None &&
                         string.IsNullOrEmpty(RobloxLaunchArgs))
                {
                    RobloxLaunchMode = LaunchMode.StudioAuth;
                    RobloxLaunchArgs = token;
                }
                else if (token.StartsWith("roblox-studio:", StringComparison.OrdinalIgnoreCase) &&
                         RobloxLaunchMode == LaunchMode.None &&
                         string.IsNullOrEmpty(RobloxLaunchArgs))
                {
                    RobloxLaunchMode = LaunchMode.Studio;
                    RobloxLaunchArgs = token;
                }
                else if (token.StartsWith("version-", StringComparison.OrdinalIgnoreCase) && !VersionFlag.Active)
                {
                    VersionFlag.Active = true;
                    VersionFlag.Data = token;
                }
                continue;
            }

            string flagPart = token.TrimStart('-');
            if (string.IsNullOrEmpty(flagPart)) continue;

            string flagName = flagPart;
            string? inlineValue = null;
            int eqIdx = flagPart.IndexOf('=');
            if (eqIdx > 0)
            {
                flagName = flagPart[..eqIdx];
                inlineValue = flagPart[(eqIdx + 1)..];
            }

            if (flagMap.TryGetValue(flagName, out var targetFlag))
            {
                targetFlag.Active = true;
                bool expectsValue = ReferenceEquals(targetFlag, PlayerFlag) ||
                                    ReferenceEquals(targetFlag, StudioFlag) ||
                                    ReferenceEquals(targetFlag, VersionFlag) ||
                                    ReferenceEquals(targetFlag, ChannelFlag) ||
                                    ReferenceEquals(targetFlag, AccountFlag) ||
                                    ReferenceEquals(targetFlag, TargetFlag) ||
                                    ReferenceEquals(targetFlag, JobIdFlag);

                if (expectsValue)
                {
                    if (inlineValue != null)
                    {
                        if (!string.IsNullOrEmpty(inlineValue))
                        {
                            targetFlag.Data = inlineValue;
                        }
                    }
                    else if (i < args.Length - 1)
                    {
                        string next = args[i + 1];
                        if (!next.StartsWith('-'))
                        {
                            targetFlag.Data = args[++i];
                        }
                    }
                }
            }
        }

        if (PlayerFlag.Active)
        {
            // Protocol invocations must never combine with destructive/privileged CLI modes
            if (UninstallFlag.Active) UninstallFlag.Active = false;
            if (InstallFlag.Active) InstallFlag.Active = false;
            if (WatcherFlag.Active) WatcherFlag.Active = false;

            RobloxLaunchMode = LaunchMode.Player;
            if (!string.IsNullOrEmpty(PlayerFlag.Data))
                RobloxLaunchArgs = PlayerFlag.Data;
        }
        else if (StudioFlag.Active)
        {
            if (UninstallFlag.Active) UninstallFlag.Active = false;
            if (InstallFlag.Active) InstallFlag.Active = false;
            if (WatcherFlag.Active) WatcherFlag.Active = false;

            RobloxLaunchMode = LaunchMode.Studio;
            if (!string.IsNullOrEmpty(StudioFlag.Data))
            {
                if (StudioFlag.Data.StartsWith("roblox-studio-auth:", StringComparison.OrdinalIgnoreCase))
                {
                    RobloxLaunchMode = LaunchMode.StudioAuth;
                    RobloxLaunchArgs = StudioFlag.Data;
                }
                else if (StudioFlag.Data.StartsWith("roblox-studio:", StringComparison.OrdinalIgnoreCase))
                {
                    RobloxLaunchArgs = StudioFlag.Data;
                }
                else
                {
                    string sanitizedPath = SanitizeStudioLocalPath(StudioFlag.Data);
                    RobloxLaunchArgs = string.IsNullOrEmpty(sanitizedPath)
                        ? string.Empty
                        : $"-task EditFile -localPlaceFile \"{sanitizedPath}\"";
                }
            }
        }
    }

    private static void RegisterFlag(Dictionary<string, LaunchFlag> map, LaunchFlag flag)
    {
        foreach (string id in flag.Identifiers.Split(','))
        {
            map[id.Trim()] = flag;
        }
    }

    internal static string SanitizeStudioLocalPath(string rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return string.Empty;
        string trimmed = rawPath.Trim().Trim('"');
        foreach (char ch in trimmed)
        {
            if (ch == '"' || char.IsControl(ch))
            {
                return string.Empty;
            }
        }
        return trimmed;
    }
}
