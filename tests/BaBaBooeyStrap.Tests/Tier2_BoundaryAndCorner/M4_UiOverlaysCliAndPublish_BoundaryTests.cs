using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.App.ViewModels;
using BaBaBooeyStrap.App.Views.Dialogs;
using BaBaBooeyStrap.Core.Companion;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Integrations.Companion;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace BaBaBooeyStrap.Tests.Tier2_BoundaryAndCorner;

[Trait("Tier", "Tier2")]
[Collection("LocalizationSingleton")]
public sealed class M4_UiOverlaysCliAndPublish_BoundaryTests : IDisposable
{
    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(AppLanguage.English);
    }

    private static void AttachSharedResources(FrameworkElement target, string languageTag, ApplicationTheme theme = ApplicationTheme.Dark)
    {
        target.Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = theme });
        target.Resources.MergedDictionaries.Add(new ControlsDictionary());
        target.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/BaBaBooeyStrap;component/Resources/Styles/AppResources.xaml", UriKind.Absolute)
        });

        var catalog = LocalizationService.Instance.GetCatalog(languageTag);
        var locDict = new ResourceDictionary();
        foreach (var pair in catalog)
        {
            locDict[pair.Key] = pair.Value;
        }
        target.Resources.MergedDictionaries.Add(locDict);
    }

    // =========================================================================
    // Feature 15 Boundaries: Shell Bounds, Layout Auditor, Opacity & Theme Fallback
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_MainWindow_ClampWindowBounds_NaNInfinityTinyAndOffscreen_ClampsSafely()
    {
        var invalid = new BaBaBooeyStrap.Core.Models.WindowState
        {
            Width = double.NaN,
            Height = double.PositiveInfinity,
            Left = -50000,
            Top = 50000
        };

        var clamped = MainWindowViewModel.ClampWindowBounds(invalid, 0, 0, 1920, 1080);
        clamped.Width.Should().Be(1040);
        clamped.Height.Should().Be(680);
        clamped.Left.Should().Be(0);
        clamped.Top.Should().Be(1080 - 680);

        var oversized = new BaBaBooeyStrap.Core.Models.WindowState
        {
            Width = 9999,
            Height = 9999,
            Left = 500,
            Top = 500
        };
        var clampedOversized = MainWindowViewModel.ClampWindowBounds(oversized, 0, 0, 1280, 720);
        clampedOversized.Width.Should().Be(1040);
        clampedOversized.Height.Should().Be(680);
        clampedOversized.Left.Should().BeLessThanOrEqualTo(1280 - clampedOversized.Width);
        clampedOversized.Top.Should().BeLessThanOrEqualTo(720 - clampedOversized.Height);
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_WpfLayoutAuditor_NegativeBindingDetection_CapturesBrokenBindingWarnings()
    {
        var warnings = StaWpfRunner.RunCapturingBindingWarnings(() =>
        {
            var tb = new TextBlock { DataContext = new object() };
            tb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("NonExistentPropertyOnObject"));
            tb.Measure(new Size(100, 30));
            tb.Arrange(new Rect(0, 0, 100, 30));
        });

        warnings.Should().NotBeEmpty();
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_WpfLayoutAuditor_ScrolledOutOfViewportControls_ClippedWithoutFalseOverlap()
    {
        StaWpfRunner.Run(() =>
        {
            // ScrollViewer at top (200px tall) containing buttons stacked to 500px tall, plus a footer button outside at Y=220..260
            var scrollStack = new StackPanel();
            for (int i = 0; i < 10; i++)
            {
                scrollStack.Children.Add(new Button { Content = $"Item {i}", Height = 45, Margin = new Thickness(0, 0, 0, 5) });
            }

            var sv = new ScrollViewer
            {
                Height = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = scrollStack
            };

            var outerBtn = new Button { Content = "Footer", Height = 40, Margin = new Thickness(0, 10, 0, 0) };
            var root = new StackPanel();
            root.Children.Add(sv);
            root.Children.Add(outerBtn);

            var cleanResult = WpfLayoutAuditor.Audit(root, 400, 300, 1.0);
            cleanResult.IsValid.Should().BeTrue(
                string.Join(Environment.NewLine, cleanResult.Violations.Select(v => $"{v.Category}: {v.Message}")));

            // Negative check: overlapping buttons inside the visible ScrollViewer viewport MUST still be flagged
            var overlapGrid = new Grid { Height = 120 };
            overlapGrid.Children.Add(new Button { Content = "A", Width = 120, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
            overlapGrid.Children.Add(new Button { Content = "B", Width = 120, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20, 10, 0, 0) });

            var overlapSv = new ScrollViewer { Height = 150, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = overlapGrid };
            var overlapResult = WpfLayoutAuditor.Audit(overlapSv, 300, 200, 1.0);
            overlapResult.Violations.Should().Contain(v => v.Category == "ControlOverlap");
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_AcrylicOpacity_ExtremeByteBoundaries_ZeroAndMaxRenderCleanly()
    {
        StaWpfRunner.Run(() =>
        {
            var dict = new ResourceDictionary();
            ThemeService.ApplyWorkspacePalette(dict, ThemePalette.ObsidianIndigo, light: false, tintOpacity: 0);
            ((SolidColorBrush)dict["WorkspaceCanvasBrush"]).Color.A.Should().Be(0);

            ThemeService.ApplyWorkspacePalette(dict, ThemePalette.DaylightPaper, light: true, tintOpacity: byte.MaxValue);
            ((SolidColorBrush)dict["WorkspaceCanvasBrush"]).Color.A.Should().Be(255);
        });
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F15")]
    public void F15_ThemeService_InvalidOrUnknownThemePaletteAndMode_FallsBackWithoutThrow()
    {
        StaWpfRunner.Run(() =>
        {
            var dict = new ResourceDictionary();
            ThemeService.ApplyWorkspacePalette(dict, (ThemePalette)999, light: false, tintOpacity: 200);
            dict.Contains("WorkspaceAccentBrush").Should().BeTrue();

            var resolved = ThemeService.ResolveApplicationTheme((ThemeMode)999, Wpf.Ui.Appearance.SystemTheme.Light);
            resolved.Should().Be(ApplicationTheme.Light);
        });
    }

    // =========================================================================
    // Feature 16 Boundaries: ViewModel Validation, Dirty Tracking & Editor Edge Cases
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F16")]
    public void F16_StudioViewModel_InvalidAndDuplicateExperienceProfiles_RejectedWithLocalizedError()
    {
        using var sandbox = new TestSandboxPaths();
        using var vm = new MainWindowViewModel(new Settings(), paths: sandbox);

        vm.Studio.SaveExperienceProfile(new ExperienceProfile { Id = "p1", Name = " ", PlaceId = 1818 }, out string? err1)
            .Should().BeFalse();
        err1.Should().NotBeNullOrWhiteSpace();

        vm.Studio.SaveExperienceProfile(new ExperienceProfile { Id = "p2", Name = "NoId", PlaceId = 0, UniverseId = 0 }, out string? err2)
            .Should().BeFalse();
        err2.Should().NotBeNullOrWhiteSpace();

        vm.Studio.SaveExperienceProfile(new ExperienceProfile { Id = "p3", Name = "Valid", PlaceId = 1818 }, out _).Should().BeTrue();
        vm.Studio.SaveExperienceProfile(new ExperienceProfile { Id = "p4", Name = "Duplicate", PlaceId = 1818 }, out string? errDup)
            .Should().BeFalse();
        errDup.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F16")]
    public async Task F16_StudioViewModel_MoveModPackOutOfBoundsAndDeleteMissingSnapshot_ReturnsFalseSafely()
    {
        using var sandbox = new TestSandboxPaths();
        using var vm = new MainWindowViewModel(new Settings(), paths: sandbox);

        (await vm.Studio.MoveModPackAsync(-1, 1)).Should().BeFalse();
        (await vm.Studio.MoveModPackAsync(0, 0)).Should().BeFalse();
        (await vm.Studio.DeleteSnapshotAsync(Guid.NewGuid().ToString("N"))).Should().BeFalse();
        Func<Task> invalidIdAct = async () => await vm.Studio.DeleteSnapshotAsync("non-existent-snapshot");
        await invalidIdAct.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F16")]
    public void F16_MainWindowViewModel_UnsavedChangesTrackingAndDiscard_RestoresOriginalSettings()
    {
        using var sandbox = new TestSandboxPaths();
        var mgr = new SettingsStore(sandbox.SettingsFile);
        mgr.Load();

        using var vm = new MainWindowViewModel(mgr.Prop, paths: sandbox, settingsManager: mgr);
        vm.HasUnsavedChanges.Should().BeFalse();

        vm.WindowIntegrations.CurrentThemeMode = ThemeMode.Light;
        vm.LaunchSettings.DeveloperMode = true;
        vm.Companion.HudOpacity = 0.52;
        vm.HasUnsavedChanges.Should().BeTrue();

        vm.DiscardChanges(mgr);
        vm.HasUnsavedChanges.Should().BeFalse();
        vm.WindowIntegrations.CurrentThemeMode.Should().Be(ThemeMode.System);
        vm.LaunchSettings.DeveloperMode.Should().BeFalse();
        vm.Companion.HudOpacity.Should().BeApproximately(0.88, 0.001);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F16")]
    public void F16_MainWindowViewModel_CorruptedProfileImport_ThrowsWithoutMutatingSettings()
    {
        using var sandbox = new TestSandboxPaths();
        var mgr = new SettingsStore(sandbox.SettingsFile);
        mgr.Load();
        mgr.Prop.BootstrapperTitle = "OriginalTitle";
        mgr.Save();

        string badBundle = Path.Combine(sandbox.Temp, "corrupt_bundle.json");
        File.WriteAllText(badBundle, "{ invalid json [");

        using var vm = new MainWindowViewModel(mgr.Prop, paths: sandbox, settingsManager: mgr);
        Action act = () => vm.ImportProfileFromFile(badBundle, mgr);
        act.Should().Throw<Exception>();
        vm.Settings.BootstrapperTitle.Should().Be("OriginalTitle");
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F16")]
    public void F16_FastFlagEditorViewModel_CommentsTrailingCommasMergeAndReview_HandlesEdgeInputs()
    {
        var vm = new FastFlagEditorViewModel();
        vm.AddFlag("FFlagExisting", "False");

        string jsonWithComments = """
            {
              // comment
              "FFlagExisting": true,
              "DFIntFps": 144,
            }
            """;
        vm.ImportJson(jsonWithComments, replaceExisting: false).Should().BeTrue();
        vm.Flags.Should().HaveCount(2);
        vm.Flags.Single(f => f.Name == "FFlagExisting").Value.Should().Be("True");

        var review = vm.ReviewChanges();
        review.Should().Contain(r => r.Name == "DFIntFps");
    }

    // =========================================================================
    // Feature 17 Boundaries: R4 Overlay Clamping, Destroyed Targets & Input Validation
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_ExtremeOpacityAndNarrowTargetWindow_ClampsSafely()
    {
        StaWpfRunner.Run(() =>
        {
            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);
            try
            {
                var snap = new CompanionHudSnapshot(1818, "Test", null, null, null, TimeSpan.Zero, TimeSpan.Zero, null, false, false, []);
                hud.ApplySnapshotVisuals(new CompanionSettings { HudOpacity = double.NaN }, snap);
                hud.Opacity.Should().BeApproximately(0.88, 0.001);

                hud.ApplySnapshotVisuals(new CompanionSettings { HudOpacity = -5.0 }, snap);
                hud.Opacity.Should().BeApproximately(0.15, 0.001);

                hud.ApplySnapshotVisuals(new CompanionSettings { HudOpacity = 9.0 }, snap);
                hud.Opacity.Should().BeApproximately(1.0, 0.001);

                var tinyTarget = new BaBaBooeyStrap.Core.Interop.User32.RECT { Left = 50, Top = 60, Right = 130, Bottom = 100 };
                var bounds = CompanionHudOverlayWindow.ComputeDockedBounds(tinyTarget, HudCorner.BottomRight, 220, 90);
                bounds.Left.Should().Be(50);
                bounds.Top.Should().Be(60);
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_DestroyedTargetHwndAndPreventedUserClose_AutoHidesWithoutCrash()
    {
        StaWpfRunner.Run(() =>
        {
            nint destroyedHwnd;
            using (var target = new E2eNativeTestWindow("TempTarget", visible: true))
            {
                destroyedHwnd = target.Hwnd;
            }

            var hud = new CompanionHudOverlayWindow();
            AttachSharedResources(hud, LocalizationService.EnglishTag);
            try
            {
                var snap = new CompanionHudSnapshot(1818, "Test", null, null, null, TimeSpan.Zero, TimeSpan.Zero, null, false, false, []);
                var settings = new CompanionSettings { ComplianceAcknowledged = true, HudEnabled = true };

                hud.Refresh(destroyedHwnd, settings, snap);
                hud.IsVisible.Should().BeFalse();

                // Regular Close() should cancel and hide without crashing subsequent Refresh calls
                hud.Close();
                hud.Refresh(nint.Zero, settings, snap);
                hud.IsVisible.Should().BeFalse();
            }
            finally
            {
                hud.ForceClose();
            }
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CommandBarOverlayWindow_ZeroAndDestroyedTargetHwnd_RestoreFocusReturnsFalseSafely()
    {
        StaWpfRunner.Run(() =>
        {
            var zeroWin = new CommandBarOverlayWindow(new CommandBarActionCallbacks(), nint.Zero);
            zeroWin.RestoreTargetFocus().Should().BeFalse();
            zeroWin.Close();

            nint deadHwnd;
            using (var target = new E2eNativeTestWindow("DeadTarget", visible: true))
            {
                deadHwnd = target.Hwnd;
            }

            var deadWin = new CommandBarOverlayWindow(new CommandBarActionCallbacks(), deadHwnd);
            deadWin.RestoreTargetFocus().Should().BeFalse();
            deadWin.RestoreTargetFocus().Should().BeFalse();
            deadWin.Close();
        });
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public void F17_CompanionHudOverlayWindow_SnapshotMoreThanThreeTimersAndBlankFields_CapsDisplayCleanly()
    {
        var timers = Enumerable.Range(1, 8)
            .Select(i => new SessionTimerEntry($"id-{i}", $"Timer-{i}", true, TimeSpan.Zero, TimeSpan.FromSeconds(i * 10), true))
            .ToList();

        var snap = new CompanionHudSnapshot(null, null, null, null, null, TimeSpan.FromSeconds(12), TimeSpan.Zero, null, false, false, timers);
        var lines = CompanionHudOverlayWindow.BuildDisplayLines(snap);

        lines[0].Should().Be("Roblox");
        lines.Should().Contain(l => l.Contains("Timer-3", StringComparison.Ordinal));
        lines.Should().NotContain(l => l.Contains("Timer-4", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Requirement", "R4")]
    [Trait("Feature", "F17")]
    [Trait("Category", "R4Companion")]
    public async Task F17_InvalidPlaceNoteIdAndCountdownInput_HandlesWithoutCrashing()
    {
        await StaWpfRunner.RunAsync(async () =>
        {
            using var sandbox = new TestSandboxPaths();
            var settingsMgr = new JsonManager<Settings>(sandbox.SettingsFile);
            var stateMgr = new JsonManager<State>(sandbox.StateFile);
            using var vm = new MainWindowViewModel(settingsMgr.Prop, paths: sandbox, stateManager: stateMgr, loadSynchronously: false);
            using var bridge = new BaBaBooeyStrap.App.Bridge.UiBridgeDispatcher(vm, settingsMgr, stateMgr, sandbox);

            // Invalid placeId via RPC safely ignores/returns empty without throwing
            string badNoteRes = await bridge.HandleMessageAsync("""{"id":"n1","method":"companion.notes.save","params":{"placeId":0,"note":"note"}}""");
            badNoteRes.Should().Contain("\"ok\":true");

            string getBadNoteRes = await bridge.HandleMessageAsync("""{"id":"n2","method":"companion.notes.get","params":{"placeId":0}}""");
            getBadNoteRes.Should().Contain("\"note\":\"\"");

            // Negative countdown clamped safely to minimum valid range by dispatcher
            string countdownRes = await bridge.HandleMessageAsync("""{"id":"c1","method":"companion.timers.startCountdown","params":{"label":"Safe","seconds":-5}}""");
            countdownRes.Should().Contain("\"ok\":true");
            vm.Companion.Timers.Should().ContainSingle();

            Action invalidPlace = () => vm.Companion.GetPlaceNote(0);
            invalidPlace.Should().Throw<ArgumentOutOfRangeException>();
        });
    }

    // =========================================================================
    // Feature 18 Boundaries: CLI Privilege & Sanitization Edge Cases
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_PrivilegeCombination_PlayerFlagClearsInstallUninstallWatcher()
    {
        var parsed = new LaunchSettings(["-player", "roblox-player:1+launchmode:play", "-uninstall", "-install", "-watcher"]);
        parsed.RobloxLaunchMode.Should().Be(LaunchMode.Player);
        parsed.UninstallFlag.Active.Should().BeFalse();
        parsed.InstallFlag.Active.Should().BeFalse();
        parsed.WatcherFlag.Active.Should().BeFalse();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_StudioPathSanitization_RejectsEmbeddedQuotesAndControlChars()
    {
        LaunchSettings.SanitizeStudioLocalPath("C:\\bad\"path.rbxl").Should().BeEmpty();
        LaunchSettings.SanitizeStudioLocalPath("C:\\bad\npath.rbxl").Should().BeEmpty();
        LaunchSettings.SanitizeStudioLocalPath("  \"C:\\valid\\place.rbxl\"  ").Should().Be("C:\\valid\\place.rbxl");

        var parsed = new LaunchSettings(["-studio", "C:\\bad\"inject.rbxl"]);
        parsed.RobloxLaunchMode.Should().Be(LaunchMode.Studio);
        parsed.RobloxLaunchArgs.Should().BeEmpty();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_EqualSignInlineAndCaseInsensitiveFlags_ParsesAccurately()
    {
        var parsed = new LaunchSettings(["--ACCOUNT=PlayerTwo", "--Place-Id=2753915549", "-JobId=job-xyz", "-NOHOLD"]);
        parsed.AccountFlag.Data.Should().Be("PlayerTwo");
        parsed.TargetFlag.Data.Should().Be("2753915549");
        parsed.JobIdFlag.Data.Should().Be("job-xyz");
        parsed.NoHoldFlag.Active.Should().BeTrue();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_EmptyTokensAndDanglingValueFlag_DoesNotThrow()
    {
        var parsed = new LaunchSettings(["", "   ", "-account"]);
        parsed.AccountFlag.Active.Should().BeTrue();
        parsed.AccountFlag.Data.Should().BeNull();
        parsed.RobloxLaunchMode.Should().Be(LaunchMode.None);
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F18")]
    public void F18_CliDispatch_NoLaunchWithMenuVsQuiet_DifferentiatesExitVsShowMenu()
    {
        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-nolaunch", "-menu"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ShowMenu);

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-nolaunch", "-quiet"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.ExitCleanly);

        BaBaBooeyStrap.App.App.ResolveCliStartupAction(new LaunchSettings(["-hold", "-nolaunch"]))
            .Should().Be(BaBaBooeyStrap.App.App.CliStartupAction.EnableHold);
    }

    // =========================================================================
    // Feature 19 Boundaries: Resource, Theme Traversal & Core Schema Hardening
    // =========================================================================

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F19")]
    public void F19_XmlThemeParser_PathTraversalAndOversizedXml_BlockedAndFallsBackToFluent()
    {
        using var sandbox = new TestSandboxPaths();
        XmlThemeParser.ResolveThemeFilePath(sandbox.CustomThemes, "..\\..\\secret").Should().BeNull();
        XmlThemeParser.ResolveThemeFilePath(sandbox.CustomThemes, @"\\server\share\theme").Should().BeNull();
        XmlThemeParser.ResolveThemeFilePath(sandbox.CustomThemes, @"C:\Windows\theme.xml").Should().BeNull();

        string hugeXml = "<Theme Name=\"Big\"><Colors Background=\"#FF111111\" Foreground=\"#FFFFFFFF\"/>" +
                         new string(' ', XmlThemeParser.MaxThemeXmlBytes + 10) + "</Theme>";
        XmlThemeParser.Parse(hugeXml).Name.Should().Be("Fluent");
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F19")]
    public void F19_XmlThemeParser_DtdEntityExpansionAttempt_ProhibitedAndFallsBackSafely()
    {
        string dtdPayload = """
            <?xml version="1.0"?>
            <!DOCTYPE Theme [<!ENTITY xxe "evil">]>
            <Theme Name="&xxe;"><Colors Background="#FF000000" Foreground="#FFFFFFFF"/></Theme>
            """;

        var parsed = XmlThemeParser.Parse(dtdPayload);
        parsed.Name.Should().Be("Fluent");
        parsed.Background.Should().Be(XmlThemeParser.DefaultBackground);
    }

    [Fact]
    [Trait("Requirement", "R3")]
    [Trait("Feature", "F19")]
    public void F19_SoundPackResources_InvalidPresetAndTraversalDestination_ThrowsSafely()
    {
        Action invalidPreset = () => BaBaBooeyStrap.Bootstrapper.Mods.SoundPackResources.GetMetadata((SoundPackPreset)999);
        invalidPreset.Should().Throw<ArgumentOutOfRangeException>();

        Action blankDest = () => BaBaBooeyStrap.Bootstrapper.Mods.SoundPackResources.Materialize(SoundPackPreset.OldJump, "   ");
        blankDest.Should().Throw<ArgumentException>();
    }

    [Fact]
    [Trait("Requirement", "R2")]
    [Trait("Feature", "F19")]
    public void F19_LocalizationService_UnknownLanguageAndMissingKey_FallsBackGracefully()
    {
        LocalizationService.Instance.ApplyLanguage((AppLanguage)999);
        LocalizationService.Instance.GetString("Str_NonExistent_Key_12345").Should().Be("Str_NonExistent_Key_12345");
        LocalizationService.Instance.GetString("Str_Common_Ready").Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    [Trait("Requirement", "R1")]
    [Trait("Feature", "F19")]
    public void F19_CoreSettingsContract_TransitionalShimsRemovedCleanly()
    {
        var props = typeof(Settings).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        props.Should().NotContain("Theme");
        props.Should().NotContain("SelectedCustomTheme");
        props.Should().NotContain("CheckAppUpdates");
        props.Should().Contain(["ThemeMode", "ThemePalette", "CustomThemeName", "CheckForAppUpdates", "ReducedMotion", "Companion"]);
    }
}
