using System.Globalization;
using System.Text.Json;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Storage;

public static class SettingsMigration
{
    public static bool MigrateFromJson(string json, Settings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (string.IsNullOrWhiteSpace(json))
        {
            EnsureInitialized(target);
            target.SettingsVersion = Settings.CurrentSettingsVersion;
            return false;
        }

        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
        });

        return MigrateFromJsonElement(doc.RootElement, target);
    }

    public static bool MigrateFromJsonElement(JsonElement root, Settings target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (root.ValueKind != JsonValueKind.Object)
        {
            EnsureInitialized(target);
            target.SettingsVersion = Settings.CurrentSettingsVersion;
            return false;
        }

        int sourceVersion = 1;
        bool hasSettingsVersion = TryGetPropertyIgnoreCase(root, nameof(Settings.SettingsVersion), out var versionEl) &&
                                  versionEl.ValueKind == JsonValueKind.Number &&
                                  versionEl.TryGetInt32(out sourceVersion);

        bool needsLegacyMigration = !hasSettingsVersion || sourceVersion < Settings.CurrentSettingsVersion;
        if (needsLegacyMigration)
        {
            if (!TryGetPropertyIgnoreCase(root, nameof(Settings.ThemeMode), out _) &&
                TryGetPropertyIgnoreCase(root, "Theme", out var legacyThemeEl))
            {
                if (TryParseLegacyTheme(legacyThemeEl, out var mappedTheme))
                {
                    target.ThemeMode = mappedTheme;
                }
            }

            if (!TryGetPropertyIgnoreCase(root, nameof(Settings.CustomThemeName), out _) &&
                TryGetPropertyIgnoreCase(root, "SelectedCustomTheme", out var legacyCustomThemeEl) &&
                legacyCustomThemeEl.ValueKind is JsonValueKind.String or JsonValueKind.Null)
            {
                target.CustomThemeName = legacyCustomThemeEl.ValueKind == JsonValueKind.Null
                    ? null
                    : legacyCustomThemeEl.GetString();
            }

            if (!TryGetPropertyIgnoreCase(root, nameof(Settings.CheckForAppUpdates), out _) &&
                TryGetPropertyIgnoreCase(root, "CheckAppUpdates", out var legacyCheckUpdatesEl) &&
                legacyCheckUpdatesEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                target.CheckForAppUpdates = legacyCheckUpdatesEl.GetBoolean();
            }

            if (TryGetPropertyIgnoreCase(root, nameof(Settings.ChannelChangeMode), out var channelModeEl) &&
                TryParseLegacyChannelChangeMode(channelModeEl, out var mappedChannelMode))
            {
                target.ChannelChangeMode = mappedChannelMode;
            }
        }

        EnsureInitialized(target);
        target.SettingsVersion = Settings.CurrentSettingsVersion;
        return needsLegacyMigration;
    }

    private static void EnsureInitialized(Settings target)
    {
        target.ExperienceProfiles ??= [];
        foreach (var profile in target.ExperienceProfiles)
        {
            profile?.NormalizeFastFlagOverrides();
        }

        target.ModPacks ??= [];
        target.Companion ??= new CompanionSettings();
        target.CustomIntegrations ??= [];
        target.CleanerDirectories ??= ["RobloxCache", "RobloxStudioCache", "RobloxLogs", "BaBaBooeyStrapLogs"];
        if (target.ReducedMotion && target.AnimationIntensity != AnimationIntensity.Reduced)
        {
            target.AnimationIntensity = AnimationIntensity.Reduced;
        }
        else if (target.AnimationIntensity == AnimationIntensity.Reduced && !target.ReducedMotion)
        {
            target.ReducedMotion = true;
        }
    }

    private static bool TryParseLegacyChannelChangeMode(JsonElement element, out ChannelChangeMode mode)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            string? raw = element.GetString()?.Trim();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int strIntVal))
            {
                return TryMapLegacyChannelChangeModeInt(strIntVal, out mode);
            }

            if (string.Equals(raw, "Automatic", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, nameof(ChannelChangeMode.ForceSwitch), StringComparison.OrdinalIgnoreCase))
            {
                mode = ChannelChangeMode.ForceSwitch;
                return true;
            }

            if (string.Equals(raw, nameof(ChannelChangeMode.Prompt), StringComparison.OrdinalIgnoreCase))
            {
                mode = ChannelChangeMode.Prompt;
                return true;
            }

            if (string.Equals(raw, nameof(ChannelChangeMode.Ignore), StringComparison.OrdinalIgnoreCase))
            {
                mode = ChannelChangeMode.Ignore;
                return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int intVal))
        {
            return TryMapLegacyChannelChangeModeInt(intVal, out mode);
        }

        mode = ChannelChangeMode.ForceSwitch;
        return false;
    }

    private static bool TryMapLegacyChannelChangeModeInt(int intVal, out ChannelChangeMode mode)
    {
        switch (intVal)
        {
            case (int)ChannelChangeMode.Automatic:
            case (int)ChannelChangeMode.ForceSwitch:
                mode = ChannelChangeMode.ForceSwitch;
                return true;
            case (int)ChannelChangeMode.Prompt:
                mode = ChannelChangeMode.Prompt;
                return true;
            case (int)ChannelChangeMode.Ignore:
                mode = ChannelChangeMode.Ignore;
                return true;
            default:
                mode = ChannelChangeMode.ForceSwitch;
                return false;
        }
    }

    private static bool TryParseLegacyTheme(JsonElement element, out ThemeMode themeMode)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            string? raw = element.GetString()?.Trim();
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int strIntVal))
            {
                themeMode = strIntVal switch
                {
                    (int)Theme.Light => ThemeMode.Light,
                    (int)Theme.Dark => ThemeMode.Dark,
                    _ => ThemeMode.System
                };
                return true;
            }

            if (string.Equals(raw, "Light", StringComparison.OrdinalIgnoreCase))
            {
                themeMode = ThemeMode.Light;
                return true;
            }
            if (string.Equals(raw, "Dark", StringComparison.OrdinalIgnoreCase))
            {
                themeMode = ThemeMode.Dark;
                return true;
            }
            if (string.Equals(raw, "Default", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(raw, "System", StringComparison.OrdinalIgnoreCase))
            {
                themeMode = ThemeMode.System;
                return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out int intVal))
        {
            themeMode = intVal switch
            {
                (int)Theme.Light => ThemeMode.Light,
                (int)Theme.Dark => ThemeMode.Dark,
                _ => ThemeMode.System
            };
            return true;
        }

        themeMode = ThemeMode.System;
        return false;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string propertyName, out JsonElement value)
    {
        if (obj.TryGetProperty(propertyName, out value))
        {
            return true;
        }

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
