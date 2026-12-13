using System.Text.Json.Serialization;

namespace BaBaBooeyStrap.Core.Models.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ThemePalette
{
    ObsidianIndigo,
    ArcticSlate,
    SakuraInk,
    EmeraldTerminal,
    DaylightPaper,
    Monochrome
}
