using System.Diagnostics;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Models;

public sealed class SavedBrowserGame
{
    public long PlaceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? ThumbnailUrl { get; set; }
    public DateTimeOffset SavedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public SavedBrowserGame Clone() => new()
    {
        PlaceId = PlaceId,
        Name = Name,
        ThumbnailUrl = ThumbnailUrl,
        SavedAtUtc = SavedAtUtc
    };
}

public sealed class CompanionSettings
{
    public bool HudEnabled { get; set; }
    public string HudHotkey { get; set; } = "Ctrl+Alt+H";
    public string CommandBarHotkey { get; set; } = "Ctrl+Alt+K";
    public double HudOpacity { get; set; } = 0.88;
    public HudCorner HudCorner { get; set; } = HudCorner.TopRight;
    public bool AutoMuteBackgroundInstances { get; set; }
    public ProcessPriorityClass ActiveInstancePriority { get; set; } = ProcessPriorityClass.Normal;
    public bool BackgroundInstanceEcoQoS { get; set; }
    public bool AutoBorderlessOnLaunch { get; set; }
    public bool ComplianceAcknowledged { get; set; }

    public List<SavedBrowserGame> SavedBrowserGames { get; set; } = [];

    public CompanionSettings Clone() => new()
    {
        HudEnabled = HudEnabled,
        HudHotkey = HudHotkey,
        CommandBarHotkey = CommandBarHotkey,
        HudOpacity = HudOpacity,
        HudCorner = HudCorner,
        AutoMuteBackgroundInstances = AutoMuteBackgroundInstances,
        ActiveInstancePriority = ActiveInstancePriority,
        BackgroundInstanceEcoQoS = BackgroundInstanceEcoQoS,
        AutoBorderlessOnLaunch = AutoBorderlessOnLaunch,
        ComplianceAcknowledged = ComplianceAcknowledged,
        SavedBrowserGames = SavedBrowserGames?.Select(g => g.Clone()).ToList() ?? []
    };
}
