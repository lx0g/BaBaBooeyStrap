using System.Globalization;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Core.Roblox;

public static class RobloxLocaleResolver
{
    public static string? NormalizeLocale(string? rawLocale)
    {
        if (string.IsNullOrWhiteSpace(rawLocale))
        {
            return null;
        }

        string trimmed = rawLocale.Trim();
        if (string.Equals(trimmed, "nil", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string normalized = trimmed.Replace('-', '_').ToLowerInvariant();
        foreach (char ch in normalized)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '"' or '+' or ':')
            {
                return null;
            }
        }

        return normalized;
    }

    public static string MapAppLanguageToRobloxLocale(AppLanguage language, CultureInfo? systemCulture = null)
    {
        return language switch
        {
            AppLanguage.TraditionalChinese => "zh_tw",
            AppLanguage.English => "en_us",
            _ => MapCultureToRobloxLocale(systemCulture ?? CultureInfo.CurrentUICulture)
        };
    }

    public static string? ResolveEffectiveLocale(Settings settings, CultureInfo? systemCulture = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? explicitLocale = NormalizeLocale(settings.Locale);
        if (settings.ForceRobloxLanguage)
        {
            return explicitLocale ?? MapAppLanguageToRobloxLocale(settings.Language, systemCulture);
        }

        return explicitLocale;
    }

    private static string MapCultureToRobloxLocale(CultureInfo culture)
    {
        string name = culture.Name;
        if (name.StartsWith("zh-TW", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-HK", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-MO", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase))
        {
            return "zh_tw";
        }

        if (name.StartsWith("zh-CN", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-SG", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
        {
            return "zh_cn";
        }

        if (name.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
        {
            return "ja_jp";
        }

        if (name.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
        {
            return "ko_kr";
        }

        return "en_us";
    }
}
