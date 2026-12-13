using System.Diagnostics;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Models;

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
        ComplianceAcknowledged = ComplianceAcknowledged
    };
}
