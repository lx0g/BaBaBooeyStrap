using System.IO;
using System.Windows;
using WindowState = System.Windows.WindowState;
using System.Windows.Media;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using FluentAssertions;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BaBaBooeyStrap.Tests.App;

[Collection("GlobalPathsIsolation")]
public class WorkspaceShellTests
{
    [Fact]
    public async Task CloseToTray_OnlyHidesWindowOnClose()
    {
        await StaWpfRunner.RunAsync(() =>
        {
            using var paths = new TestSandboxPaths();
            using var tray = new NotifyIconWrapper(headlessMode: true);
            var settings = new JsonManager<Settings>(paths.SettingsFile);
            settings.Prop.MinimizeToTray = true;
            var state = new JsonManager<State>(paths.StateFile);
            var vm = new MainWindowViewModel(settings.Prop, paths: paths, stateManager: state, settingsManager: settings);
            var window = new MainWindow(vm, settings, state, tray, paths: paths, skipWebViewInit: true)
            {
                ShowActivated = false,
                Left = -8000,
                Top = -8000
            };
            try
            {
                window.Show();
                StaWpfRunner.PumpDispatcher();
                window.WindowState = WindowState.Minimized;
                StaWpfRunner.PumpDispatcher();
                window.WindowState.Should().Be(WindowState.Minimized);
                window.IsVisible.Should().BeTrue();
                tray.IsWindowVisible.Should().BeTrue();

                window.WindowState = WindowState.Normal;
                window.Close();
                StaWpfRunner.PumpDispatcher();
                window.IsVisible.Should().BeFalse();
                tray.IsWindowVisible.Should().BeFalse();
                tray.IsTrayActive.Should().BeTrue();
            }
            finally
            {
                window.ForceClose();
            }
            return Task.CompletedTask;
        });
    }

    [Theory]
    [InlineData(680, 520)]
    [InlineData(1180, 760)]
    public async Task EmbeddedWebUiShell_RendersHostChromeAndSwitchesSkinsCleanlyAtBothWindowSizes(int width, int height)
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var paths = new TestSandboxPaths();
            var settings = new JsonManager<Settings>(paths.SettingsFile);
            settings.Prop.ReducedMotion = true;
            var state = new JsonManager<State>(paths.StateFile);
            var vm = new MainWindowViewModel(settings.Prop, paths: paths, stateManager: state, settingsManager: settings);
            var window = new MainWindow(vm, settings, state, paths: paths, skipWebViewInit: true)
            {
                Width = width,
                Height = height,
                ShowActivated = false,
                ShowInTaskbar = false,
                Left = -8000,
                Top = -8000
            };

            try
            {
                window.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
                window.Resources.MergedDictionaries.Add(new ControlsDictionary());
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/BaBaBooeyStrap;component/Resources/Styles/AppResources.xaml")
                });
                foreach (var pair in LocalizationService.Instance.GetCatalog(LocalizationService.EnglishTag))
                    window.Resources[pair.Key] = pair.Value;

                window.Show();
                StaWpfRunner.PumpDispatcher();
                window.UpdateLayout();

                MainWindow.IsWebUiEmbeddedResourceAvailable().Should().BeTrue();
                using (var htmlStream = MainWindow.OpenWebUiEmbeddedResourceStream())
                {
                    htmlStream.Should().NotBeNull();
                    using var reader = new StreamReader(htmlStream!);
                    string html = reader.ReadToEnd();
                    html.Should().Contain("<html");
                    html.Should().Contain("root");
                }

                window.RootHostGrid.ActualWidth.Should().BeGreaterThanOrEqualTo(Math.Max(600, window.ActualWidth - 20));
                window.RootHostGrid.ActualHeight.Should().BeGreaterThanOrEqualTo(Math.Max(460, window.ActualHeight - 20));

                // Switch across all 3 independent skins via RPC bridge and verify host chrome updates
                foreach (var skin in Enum.GetValues<UiStyle>())
                {
                    string patchJson = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        id = $"skin-{skin}",
                        method = "settings.patch",
                        @params = new { uiStyle = skin.ToString() }
                    });
                    string res = await window.Bridge.HandleMessageAsync(patchJson);
                    res.Should().Contain("\"ok\":true");
                    settings.Prop.UiStyle.Should().Be(skin);
                    vm.WindowIntegrations.CurrentUiStyle.Should().Be(skin);
                    StaWpfRunner.PumpDispatcher();
                }

                vm.WindowIntegrations.UseAcrylicBackground = true;
                vm.WindowIntegrations.AcrylicBackgroundOpacity = 158;
                StaWpfRunner.PumpDispatcher();
                ((SolidColorBrush)window.Resources["WorkspaceCanvasBrush"]).Color.A.Should().Be(158);

                var previousAccent = ((SolidColorBrush)window.Resources["WorkspaceAccentBrush"]).Color;
                vm.WindowIntegrations.CurrentPalette = ThemePalette.EmeraldTerminal;
                StaWpfRunner.PumpDispatcher();
                ((SolidColorBrush)window.Resources["WorkspaceAccentBrush"]).Color.Should().NotBe(previousAccent);
            }
            finally
            {
                window.ForceClose();
            }
        });
    }
}
