using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using FluentAssertions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using Xunit;

namespace BaBaBooeyStrap.Tests.App;

[CollectionDefinition("LocalizationSingleton", DisableParallelization = true)]
public sealed class LocalizationSingletonCollection
{
}

[Collection("LocalizationSingleton")]
public sealed partial class LocalizationAndThemeTests : IDisposable
{
    private readonly string _tempDir;

    public LocalizationAndThemeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"BBBS_L10n_Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [GeneratedRegex(@"\{(\d+)(?:[^}]*)\}")]
    private static partial Regex FormatPlaceholderRegex();

    [Fact]
    public void Catalogs_EnUsAndZhTw_HaveIdenticalKeysAndFormatPlaceholders()
    {
        var service = new LocalizationService();
        var en = service.GetCatalog(LocalizationService.EnglishTag);
        var zh = service.GetCatalog(LocalizationService.TraditionalChineseTag);

        en.Should().NotBeEmpty();
        zh.Should().NotBeEmpty();
        zh.Keys.Should().BeEquivalentTo(en.Keys);

        foreach (var key in en.Keys)
        {
            en[key].Should().NotBeNullOrWhiteSpace($"en-US key '{key}' must have a non-empty value");
            zh[key].Should().NotBeNullOrWhiteSpace($"zh-TW key '{key}' must have a non-empty value");

            var enPlaceholders = FormatPlaceholderRegex().Matches(en[key])
                .Select(m => m.Groups[1].Value)
                .Distinct()
                .OrderBy(x => x)
                .ToList();

            var zhPlaceholders = FormatPlaceholderRegex().Matches(zh[key])
                .Select(m => m.Groups[1].Value)
                .Distinct()
                .OrderBy(x => x)
                .ToList();

            zhPlaceholders.Should().Equal(enPlaceholders, $"format placeholders for key '{key}' must match between en-US and zh-TW");
        }
    }

    [Theory]
    [InlineData(AppLanguage.Auto, "zh-TW", LocalizationService.TraditionalChineseTag)]
    [InlineData(AppLanguage.Auto, "zh-HK", LocalizationService.TraditionalChineseTag)]
    [InlineData(AppLanguage.Auto, "zh-MO", LocalizationService.TraditionalChineseTag)]
    [InlineData(AppLanguage.Auto, "zh-Hant", LocalizationService.TraditionalChineseTag)]
    [InlineData(AppLanguage.Auto, "zh-CN", LocalizationService.EnglishTag)]
    [InlineData(AppLanguage.Auto, "en-US", LocalizationService.EnglishTag)]
    [InlineData(AppLanguage.Auto, "ja-JP", LocalizationService.EnglishTag)]
    [InlineData(AppLanguage.TraditionalChinese, "en-US", LocalizationService.TraditionalChineseTag)]
    [InlineData(AppLanguage.English, "zh-TW", LocalizationService.EnglishTag)]
    public void ResolveEffectiveLanguageTag_HandlesAutoAndExplicitLanguages(
        AppLanguage language,
        string cultureName,
        string expectedTag)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        string actual = LocalizationService.ResolveEffectiveLanguageTag(language, culture);
        actual.Should().Be(expectedTag);
    }

    [Fact]
    public void ApplyLanguage_LiveSwitchesStringsAndEnumDisplay_AndFallsBackToEnglish()
    {
        var service = new LocalizationService();
        var observedTags = new List<string>();
        service.LanguageChanged += (_, tag) => observedTags.Add(tag);

        service.CurrentLanguageTag.Should().Be(LocalizationService.EnglishTag);
        service.GetString("Str_MainWindow_Save").Should().Be("Save");
        service.GetEnumDisplay(ThemeMode.Dark).Should().Be("Dark");

        service.ApplyLanguage(AppLanguage.TraditionalChinese);

        observedTags.Should().ContainSingle().Which.Should().Be(LocalizationService.TraditionalChineseTag);
        service.CurrentLanguageTag.Should().Be(LocalizationService.TraditionalChineseTag);
        service.GetString("Str_MainWindow_Save").Should().Be("儲存");
        service.GetEnumDisplay(ThemeMode.Dark).Should().Be("深色");
        service.GetEnumDisplay(CleanerOptions.TwoWeeks).Should().Be("2 週");
        service.GetString("NonExistent_Localization_Key").Should().Be("NonExistent_Localization_Key");

        service.ApplyLanguage(AppLanguage.English);
        service.CurrentLanguageTag.Should().Be(LocalizationService.EnglishTag);
        service.GetString("Str_MainWindow_Save").Should().Be("Save");
    }

    [Fact]
    public void Settings_LanguagePersistence_IsIndependentOfRobloxLocale()
    {
        string settingsPath = Path.Combine(_tempDir, "Settings.json");
        var manager = new JsonManager<Settings>(settingsPath);
        manager.Prop.Language = AppLanguage.TraditionalChinese;
        manager.Prop.Locale = "ja_jp";
        manager.Save();

        var reloaded = new JsonManager<Settings>(settingsPath);
        reloaded.Load();
        reloaded.Prop.Language.Should().Be(AppLanguage.TraditionalChinese);
        reloaded.Prop.Locale.Should().Be("ja_jp");
    }

    [Fact]
    public void MainWindowViewModel_LanguageSwitch_UpdatesDynamicTextsAndPreservesNavigationTabsContract()
    {
        try
        {
            LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
            var settings = new Settings();
            using var paths = new TestSandboxPaths();
            var vm = new MainWindowViewModel(settings, paths: paths);

            vm.NavigationTabs.Should().Equal(
                "Home", "Accounts", "Studio", "Companion", "Settings");

            vm.WindowIntegrations.AvailableLanguages.Should().Contain(new[]
            {
                AppLanguage.Auto,
                AppLanguage.TraditionalChinese,
                AppLanguage.English
            });

            vm.WindowIntegrations.CurrentLanguage = AppLanguage.TraditionalChinese;

            settings.Language.Should().Be(AppLanguage.TraditionalChinese);
            LocalizationService.Instance.CurrentLanguageTag.Should().Be(LocalizationService.TraditionalChineseTag);
            vm.StatusMessage.Should().Be("就緒");
            vm.LaunchSettings.CdnTestResult.Should().Be("尚未測試");
            vm.AccountManagement.MultiInstanceStatusText.Should().StartWith("多開狀態：");
            vm.NavigationTabs.Should().Equal(
                "Home", "Accounts", "Studio", "Companion", "Settings");
        }
        finally
        {
            LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
        }
    }

    [Theory]
    [InlineData(ThemeMode.Light, SystemTheme.Dark, ApplicationTheme.Light)]
    [InlineData(ThemeMode.Dark, SystemTheme.Light, ApplicationTheme.Dark)]
    [InlineData(ThemeMode.System, SystemTheme.Light, ApplicationTheme.Light)]
    [InlineData(ThemeMode.System, SystemTheme.HCWhite, ApplicationTheme.Light)]
    [InlineData(ThemeMode.System, SystemTheme.Dark, ApplicationTheme.Dark)]
    [InlineData(ThemeMode.System, SystemTheme.HCBlack, ApplicationTheme.Dark)]
    public void ThemeService_ResolveApplicationTheme_RespectsLightDarkAndSystemThemeMode(
        ThemeMode requestedThemeMode,
        SystemTheme simulatedSystemTheme,
        ApplicationTheme expectedAppTheme)
    {
        var resolved = ThemeService.ResolveApplicationTheme(requestedThemeMode, simulatedSystemTheme);
        resolved.Should().Be(expectedAppTheme);
    }

    [Fact]
    public void AllUiSkinsAndPalettes_OnStaThread_MaintainReadableTextContrastAcrossDarkAndLight()
    {
        int checkedCombinations = 0;
        Color? darkTextColor = null;
        Color? lightTextColor = null;

        StaWpfRunner.Run(() =>
        {
            MainWindow? window = null;
            try
            {
                LocalizationService.Instance.ApplyLanguage(AppLanguage.TraditionalChinese);

                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    foreach (var palette in Enum.GetValues<ThemePalette>())
                    {
                        var darkTokens = UiSkinVisualTokens.Resolve(skin, palette, isLight: false);
                        double darkLum = (0.2126 * darkTokens.TextPrimaryColor.R + 0.7152 * darkTokens.TextPrimaryColor.G + 0.0722 * darkTokens.TextPrimaryColor.B) / 255.0;
                        darkLum.Should().BeGreaterThan(0.6, $"{skin}/{palette} dark mode primary text must be light-colored (actual {darkTokens.TextPrimaryColor})");

                        var lightTokens = UiSkinVisualTokens.Resolve(skin, palette, isLight: true);
                        double lightLum = (0.2126 * lightTokens.TextPrimaryColor.R + 0.7152 * lightTokens.TextPrimaryColor.G + 0.0722 * lightTokens.TextPrimaryColor.B) / 255.0;
                        lightLum.Should().BeLessThan(0.3, $"{skin}/{palette} light mode primary text must be dark-colored (actual {lightTokens.TextPrimaryColor})");

                        checkedCombinations += 2;
                    }
                }

                string tempDir = Path.Combine(Path.GetTempPath(), $"BBBS_LocTheme_{Guid.NewGuid():N}");
                var paths = new PathProvider(tempDir);
                paths.EnsureDirectoriesExist();
                var settingsMgr = new JsonManager<Settings>(paths.SettingsFile);
                settingsMgr.Prop.ThemeMode = ThemeMode.Dark;
                var stateMgr = new JsonManager<State>(paths.StateFile);
                var vm = new MainWindowViewModel(settingsMgr.Prop, paths: paths, stateManager: stateMgr);

                window = new MainWindow(vm, settingsMgr, stateMgr, paths: paths, skipWebViewInit: true)
                {
                    Width = 960,
                    Height = 640,
                    Left = -8000,
                    Top = -8000,
                    ShowActivated = false,
                    ShowInTaskbar = false
                };
                window.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
                window.Resources.MergedDictionaries.Add(new ControlsDictionary());
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/BaBaBooeyStrap;component/Resources/Styles/AppResources.xaml", UriKind.Absolute)
                });
                window.Show();
                StaWpfRunner.PumpDispatcher();

                var darkBrush = window.LoadingTitle.Foreground as SolidColorBrush;
                darkBrush.Should().NotBeNull();
                darkTextColor = darkBrush!.Color;
                ((0.2126 * darkBrush.Color.R + 0.7152 * darkBrush.Color.G + 0.0722 * darkBrush.Color.B) / 255.0).Should().BeGreaterThan(0.6);

                vm.WindowIntegrations.CurrentThemeMode = ThemeMode.Light;
                StaWpfRunner.PumpDispatcher();
                var lightBrush = window.LoadingTitle.Foreground as SolidColorBrush;
                lightBrush.Should().NotBeNull();
                lightTextColor = lightBrush!.Color;
                ((0.2126 * lightBrush.Color.R + 0.7152 * lightBrush.Color.G + 0.0722 * lightBrush.Color.B) / 255.0).Should().BeLessThan(0.3);
            }
            finally
            {
                window?.ForceClose();
                StaWpfRunner.PumpDispatcher();
                LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
            }
        });

        checkedCombinations.Should().Be(Enum.GetValues<UiStyle>().Length * Enum.GetValues<ThemePalette>().Length * 2);
        darkTextColor.Should().NotBeNull();
        lightTextColor.Should().NotBeNull();
    }
}
