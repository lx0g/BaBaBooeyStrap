using System.Text.Json;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Models;

public sealed class ExperienceProfile
{
    private Dictionary<string, object> _fastFlagOverrides = new(StringComparer.OrdinalIgnoreCase);

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public long? PlaceId { get; set; }
    public long? UniverseId { get; set; }

    public Dictionary<string, object> FastFlagOverrides
    {
        get => _fastFlagOverrides;
        set
        {
            var normalized = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            if (value != null)
            {
                foreach (var kvp in value)
                {
                    if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null)
                    {
                        continue;
                    }

                    object? normalizedVal = NormalizeJsonValue(kvp.Value);
                    if (normalizedVal != null)
                    {
                        normalized[kvp.Key.Trim()] = normalizedVal;
                    }
                }
            }
            _fastFlagOverrides = normalized;
        }
    }

    public RobloxClientSettingsProfile? ClientSettings { get; set; }
    public SoundPackPreset? PreferredSoundPack { get; set; }
    public List<string>? EnabledModPackIds { get; set; }
    public string? WindowLayoutPreset { get; set; }
    public bool? CompanionHudEnabled { get; set; }
    public string Notes { get; set; } = string.Empty;

    public void NormalizeFastFlagOverrides()
    {
        FastFlagOverrides = _fastFlagOverrides;
    }

    public ExperienceProfile Clone()
    {
        var clonedOverrides = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in _fastFlagOverrides)
        {
            if (string.IsNullOrWhiteSpace(kvp.Key) || kvp.Value == null)
            {
                continue;
            }

            object? normalized = NormalizeJsonValue(kvp.Value);
            if (normalized != null)
            {
                clonedOverrides[kvp.Key.Trim()] = normalized;
            }
        }

        return new ExperienceProfile
        {
            Id = Id,
            Name = Name,
            PlaceId = PlaceId,
            UniverseId = UniverseId,
            FastFlagOverrides = clonedOverrides,
            ClientSettings = ClientSettings?.Clone(),
            PreferredSoundPack = PreferredSoundPack,
            EnabledModPackIds = EnabledModPackIds?.Where(s => s != null).ToList(),
            WindowLayoutPreset = WindowLayoutPreset,
            CompanionHudEnabled = CompanionHudEnabled,
            Notes = Notes
        };
    }

    internal static object? NormalizeJsonValue(object? value)
    {
        if (value is JsonElement el)
        {
            return el.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.Number => el.TryGetInt64(out long l) ? (object)l : el.GetDouble(),
                JsonValueKind.String => el.GetString() ?? string.Empty,
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => el.GetRawText()
            };
        }

        return value;
    }
}
