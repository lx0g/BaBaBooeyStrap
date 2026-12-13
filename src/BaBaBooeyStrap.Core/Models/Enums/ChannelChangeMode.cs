using System.Text.Json.Serialization;

namespace BaBaBooeyStrap.Core.Models.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChannelChangeMode
{
    Automatic = 0, // Transitional alias kept until M4 updates LaunchSettingsViewModel
    Prompt = 1,
    Ignore = 2,
    ForceSwitch = 3
}
