using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class FastFlagPresetCatalogTests
{
    [Fact]
    public void Catalog_AllCategories_ArePopulated()
    {
        foreach (var category in Enum.GetValues<FastFlagPresetCategory>())
        {
            FastFlagPresetCatalog.GetByCategory(category).Should().NotBeEmpty(
                $"category {category} should have at least one curated preset");
        }
    }

    [Fact]
    public void Catalog_PresetFlags_IncludesAllCorePresetsAndCuratedGallery()
    {
        foreach (var (key, flagName) in FastFlagPresets.PresetFlags)
        {
            FastFlagPresetCatalog.PresetFlags.Should().ContainKey(key);
            FastFlagPresetCatalog.PresetFlags[key].Should().Be(flagName);
        }

        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("Rendering.Mode.OpenGL");
        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("Rendering.TextureQuality");
        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("Rendering.Lighting.Future");
        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("UI.FontSizePadding");
        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("System.TargetFps");
        FastFlagPresetCatalog.PresetFlags.Should().ContainKey("Telemetry.DisableV2Counter");
    }

    [Fact]
    public void Catalog_AllowlistMetadata_MatchesInspectorTruthfully()
    {
        foreach (var entry in FastFlagPresetCatalog.All)
        {
            var result = FastFlagInspectorService.Inspect(entry.FlagName, entry.DefaultValue);
            result.ExpectedType.Should().Be(entry.ExpectedType);

            if (entry.IsAllowlisted)
            {
                result.SafetyLevel.Should().BeOneOf(
                    FastFlagSafetyLevel.AllowlistSafe,
                    FastFlagSafetyLevel.VisualRisky);
            }
            else
            {
                result.SafetyLevel.Should().Be(
                    FastFlagSafetyLevel.DeprecatedOrIgnored,
                    $"non-allowlisted entry {entry.PresetKey} ({entry.FlagName}) must not claim allowlist safety");
            }
        }
    }

    [Fact]
    public void TryGetEntry_CaseInsensitiveAndHandlesInvalidKeys()
    {
        FastFlagPresetCatalog.TryGetEntry("rendering.mode.opengl", out var entry).Should().BeTrue();
        entry.Should().NotBeNull();
        entry!.FlagName.Should().Be("FFlagDebugGraphicsPreferOpenGL");
        entry.MutualExclusionGroup.Should().Be("RenderingApi");

        FastFlagPresetCatalog.TryGetEntry("   ", out var empty).Should().BeFalse();
        empty.Should().BeNull();
    }
}
