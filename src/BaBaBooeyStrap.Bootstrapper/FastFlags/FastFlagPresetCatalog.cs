using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Bootstrapper.FastFlags;

public enum FastFlagPresetCategory
{
    RenderingApi,
    Msaa,
    FrmQuality,
    MeshLod,
    DpiScale,
    ManualFullscreen,
    LightingTechnology,
    TextureQuality,
    FontSize,
    SkyAndClouds,
    FpsAndTelemetry,
    Accessibility
}

public sealed record FastFlagPresetEntry(
    string PresetKey,
    FastFlagPresetCategory Category,
    string FlagName,
    object DefaultValue,
    FastFlagType ExpectedType,
    int? MinValue,
    int? MaxValue,
    bool IsAllowlisted,
    string? MutualExclusionGroup = null,
    string? Description = null);

public static class FastFlagPresetCatalog
{
    public static IReadOnlyList<FastFlagPresetEntry> All { get; } =
    [
        // Rendering API (Allowlisted, mutually exclusive)
        new("Rendering.Mode.D3D11", FastFlagPresetCategory.RenderingApi, "FFlagDebugGraphicsPreferD3D11", true, FastFlagType.Boolean, null, null, true, "RenderingApi", "Prefer Direct3D 11 rendering backend."),
        new("Rendering.Mode.Vulkan", FastFlagPresetCategory.RenderingApi, "FFlagDebugGraphicsPreferVulkan", true, FastFlagType.Boolean, null, null, true, "RenderingApi", "Prefer Vulkan rendering backend."),
        new("Rendering.Mode.OpenGL", FastFlagPresetCategory.RenderingApi, "FFlagDebugGraphicsPreferOpenGL", true, FastFlagType.Boolean, null, null, true, "RenderingApi", "Prefer OpenGL rendering backend."),

        // MSAA (Allowlisted)
        new("Rendering.MSAA", FastFlagPresetCategory.Msaa, "FIntDebugForceMSAASamples", 4, FastFlagType.Integer, 0, 8, true, null, "Force multisample anti-aliasing sample count."),

        // FRM Quality (Allowlisted)
        new("Rendering.FRMQualityOverride", FastFlagPresetCategory.FrmQuality, "DFIntDebugFRMQualityLevelOverride", 1, FastFlagType.Integer, 1, 21, true, null, "Override Frame Rate Manager quality level (1-21)."),

        // Mesh LOD
        new("Geometry.MeshLOD.Static", FastFlagPresetCategory.MeshLod, "DFIntCSGLevelOfDetailSwitchingDistanceStatic", 0, FastFlagType.Integer, 0, 3, false, null, "Static CSG mesh LOD switching distance tier."),
        new("Geometry.MeshLOD.L0", FastFlagPresetCategory.MeshLod, "DFIntCSGLevelOfDetailSwitchingDistance", 250, FastFlagType.Integer, 0, 1000, true, null, "CSG LOD level 0 switching distance."),
        new("Geometry.MeshLOD.L12", FastFlagPresetCategory.MeshLod, "DFIntCSGLevelOfDetailSwitchingDistanceL12", 500, FastFlagType.Integer, 0, 1000, true, null, "CSG LOD level 1-2 switching distance."),
        new("Geometry.MeshLOD.L23", FastFlagPresetCategory.MeshLod, "DFIntCSGLevelOfDetailSwitchingDistanceL23", 750, FastFlagType.Integer, 0, 1000, true, null, "CSG LOD level 2-3 switching distance."),
        new("Geometry.MeshLOD.L34", FastFlagPresetCategory.MeshLod, "DFIntCSGLevelOfDetailSwitchingDistanceL34", 1000, FastFlagType.Integer, 0, 1000, true, null, "CSG LOD level 3-4 switching distance."),

        // DPI Scale (Allowlisted)
        new("Rendering.DisableScaling", FastFlagPresetCategory.DpiScale, "DFFlagDisableDPIScale", true, FastFlagType.Boolean, null, null, true, null, "Disable automatic Windows DPI display scaling."),

        // Manual Fullscreen (Allowlisted)
        new("Rendering.ManualFullscreen", FastFlagPresetCategory.ManualFullscreen, "FFlagHandleAltEnterFullscreenManually", false, FastFlagType.Boolean, null, null, true, null, "Handle Alt+Enter fullscreen switching manually."),

        // Texture Quality (Allowlisted)
        new("Rendering.Texture.Enabled", FastFlagPresetCategory.TextureQuality, "DFFlagTextureQualityOverrideEnabled", true, FastFlagType.Boolean, null, null, true, null, "Enable texture quality level override."),
        new("Rendering.TextureQuality", FastFlagPresetCategory.TextureQuality, "DFIntTextureQualityOverride", 3, FastFlagType.Integer, 0, 3, true, null, "Compound preset enabling and setting texture quality (0-3)."),

        // Lighting Technology
        new("Rendering.Lighting.PauseVoxelizer", FastFlagPresetCategory.LightingTechnology, "DFFlagDebugPauseVoxelizer", true, FastFlagType.Boolean, null, null, true, null, "Pause lighting voxelizer updates (may affect lighting visuals)."),
        new("Rendering.Lighting.Voxel", FastFlagPresetCategory.LightingTechnology, "DFFlagDebugRenderForceTechnologyVoxel", true, FastFlagType.Boolean, null, null, false, "LightingTech", "Force Voxel lighting technology."),
        new("Rendering.Lighting.ShadowMap", FastFlagPresetCategory.LightingTechnology, "DFFlagDebugForceFutureIsBrightPhase2", true, FastFlagType.Boolean, null, null, false, "LightingTech", "Force ShadowMap (Future Is Bright Phase 2) lighting."),
        new("Rendering.Lighting.Future", FastFlagPresetCategory.LightingTechnology, "FFlagDebugForceFutureIsBrightPhase3", true, FastFlagType.Boolean, null, null, false, "LightingTech", "Force Future (Future Is Bright Phase 3) lighting."),
        new("Rendering.Lighting.DisablePostFX", FastFlagPresetCategory.LightingTechnology, "FFlagDisablePostFx", true, FastFlagType.Boolean, null, null, false, null, "Disable post-processing visual effects."),

        // Font Size
        new("UI.FontSizePadding", FastFlagPresetCategory.FontSize, "FIntFontSizePadding", 1, FastFlagType.Integer, 0, 32, false, null, "Adjust UI font size padding (0-32)."),

        // Sky, Clouds & Environment
        new("Rendering.Sky.Gray", FastFlagPresetCategory.SkyAndClouds, "FFlagDebugSkyGray", true, FastFlagType.Boolean, null, null, true, null, "Replace skybox with flat gray color."),
        new("Rendering.Clouds.Disable", FastFlagPresetCategory.SkyAndClouds, "FFlagRenderNoClouds", true, FastFlagType.Boolean, null, null, false, null, "Disable dynamic sky clouds rendering."),
        new("Rendering.Grass.MaxDistance", FastFlagPresetCategory.SkyAndClouds, "FIntFRMMaxGrassDistance", 250, FastFlagType.Integer, 0, 1000, true, null, "Maximum grass rendering distance."),
        new("Rendering.Grass.MinDistance", FastFlagPresetCategory.SkyAndClouds, "FIntFRMMinGrassDistance", 0, FastFlagType.Integer, 0, 1000, true, null, "Minimum grass rendering distance."),

        // FPS & Telemetry
        new("System.TargetFps", FastFlagPresetCategory.FpsAndTelemetry, "DFIntTaskSchedulerTargetFps", 144, FastFlagType.Integer, 0, 1000, false, null, "Target frame rate cap for TaskScheduler (0-1000)."),
        new("System.DisplayFps", FastFlagPresetCategory.FpsAndTelemetry, "FFlagDebugDisplayFPS", true, FastFlagType.Boolean, null, null, false, null, "Display built-in debug FPS counter."),
        new("Telemetry.DisableV2Counter", FastFlagPresetCategory.FpsAndTelemetry, "FFlagDebugDisableTelemetryV2Counter", true, FastFlagType.Boolean, null, null, false, null, "Disable Roblox V2 counter telemetry."),
        new("Telemetry.DisableEventIngest", FastFlagPresetCategory.FpsAndTelemetry, "FFlagDebugDisableTelemetryEventIngest", true, FastFlagType.Boolean, null, null, false, null, "Disable Roblox event ingest telemetry."),
        new("Telemetry.DisablePoint", FastFlagPresetCategory.FpsAndTelemetry, "FFlagDebugDisableTelemetryPoint", true, FastFlagType.Boolean, null, null, false, null, "Disable Roblox point telemetry."),

        // Accessibility (Allowlisted)
        new("Accessibility.GrassMotion", FastFlagPresetCategory.Accessibility, "FIntGrassMovementReducedMotionFactor", 0, FastFlagType.Integer, 0, 100, true, null, "Reduce grass wind motion intensity for accessibility.")
    ];

    public static IReadOnlyDictionary<string, string> PresetFlags { get; } = BuildPresetFlags();

    private static IReadOnlyDictionary<string, string> BuildPresetFlags()
    {
        var map = new Dictionary<string, string>(FastFlagPresets.PresetFlags, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in All)
        {
            map[entry.PresetKey] = entry.FlagName;
        }
        return map;
    }

    public static IReadOnlyList<FastFlagPresetEntry> GetByCategory(FastFlagPresetCategory category)
        => All.Where(e => e.Category == category).ToArray();

    public static bool TryGetEntry(string presetKey, out FastFlagPresetEntry? entry)
    {
        if (string.IsNullOrWhiteSpace(presetKey))
        {
            entry = null;
            return false;
        }

        entry = All.FirstOrDefault(e => string.Equals(e.PresetKey, presetKey.Trim(), StringComparison.OrdinalIgnoreCase));
        return entry is not null;
    }
}
