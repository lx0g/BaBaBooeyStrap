using System.Text.Json.Serialization;

namespace BaBaBooeyStrap.Core.Models.Enums;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SoundPackPreset
{
    Default,
    OldJump,
    OldWalk,
    OldGetUp,
    Empty,
    Custom
}
