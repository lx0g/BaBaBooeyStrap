using System.Text.Json;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Bootstrapper.FastFlags;

public sealed class FastFlagInspectorService(FastFlagManager manager, string snapshotsDirectory) : IFastFlagInspectorService
{
    // https://devforum.roblox.com/t/allowlist-for-local-client-configuration-via-fast-flags/3966569
    private static readonly HashSet<string> Allowlist = new(StringComparer.Ordinal)
    {
        "DFIntCSGLevelOfDetailSwitchingDistance", "DFIntCSGLevelOfDetailSwitchingDistanceL12",
        "DFIntCSGLevelOfDetailSwitchingDistanceL23", "DFIntCSGLevelOfDetailSwitchingDistanceL34",
        "FFlagHandleAltEnterFullscreenManually", "DFFlagTextureQualityOverrideEnabled", "DFIntTextureQualityOverride",
        "FIntDebugForceMSAASamples", "DFFlagDisableDPIScale", "FFlagDebugGraphicsPreferD3D11",
        "FFlagDebugSkyGray", "DFFlagDebugPauseVoxelizer", "DFIntDebugFRMQualityLevelOverride",
        "FIntFRMMaxGrassDistance", "FIntFRMMinGrassDistance", "FFlagDebugGraphicsPreferVulkan",
        "FFlagDebugGraphicsPreferOpenGL", "FIntGrassMovementReducedMotionFactor"
    };

    public FastFlagInspectionResult InspectFlag(string key, object? value)
        => Inspect(key, value);

    public static FastFlagInspectionResult Inspect(string key, object? value)
    {
        string trimmedKey = (key ?? string.Empty).Trim();
        var type = FastFlag.InferType(trimmedKey);
        var normalized = CanonicalValue(trimmedKey, value);
        bool valid = type switch
        {
            FastFlagType.Boolean => normalized is bool,
            FastFlagType.Integer => normalized is long,
            FastFlagType.Log => normalized is long or string,
            FastFlagType.String => normalized is string,
            _ => false
        };
        if (!valid)
            return new(trimmedKey, value, FastFlagSafetyLevel.InvalidPrefixOrType, type, "Check the flag prefix and value type.");
        if (!Allowlist.Contains(trimmedKey))
        {
            string? exactMatch = Allowlist.FirstOrDefault(a => string.Equals(a, trimmedKey, StringComparison.OrdinalIgnoreCase));
            string note = exactMatch != null
                ? $"Allowlisted flag casing mismatch; expected '{exactMatch}'."
                : "Missing from the bundled Player allowlist.";
            return new(trimmedKey, value, FastFlagSafetyLevel.DeprecatedOrIgnored, type, note);
        }
        if (trimmedKey == "DFFlagDebugPauseVoxelizer" && normalized is true)
            return new(trimmedKey, value, FastFlagSafetyLevel.VisualRisky, type, "Pausing the voxelizer can affect lighting.");
        if (trimmedKey == "FFlagDebugSkyGray" && normalized is true)
            return new(trimmedKey, value, FastFlagSafetyLevel.VisualRisky, type, "Forces a flat gray skybox across all experiences.");
        return new(trimmedKey, value, FastFlagSafetyLevel.AllowlistSafe, type);
    }

    public IReadOnlyList<FastFlagDiffEntry> ComputeDiff(IReadOnlyDictionary<string, object?> current,
        IReadOnlyDictionary<string, object?> proposed)
        => Compare(current, proposed);

    public static IReadOnlyList<FastFlagDiffEntry> Compare(IReadOnlyDictionary<string, object?> current,
        IReadOnlyDictionary<string, object?> proposed)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(proposed);

        var comparer = StringComparer.OrdinalIgnoreCase;
        var before = new Dictionary<string, object?>(current, comparer);
        var after = new Dictionary<string, object?>(proposed, comparer);
        var result = new List<FastFlagDiffEntry>();
        foreach (var key in before.Keys.Union(after.Keys, comparer).Order(comparer))
        {
            bool had = before.TryGetValue(key, out var oldValue);
            bool has = after.TryGetValue(key, out var newValue);
            if (had && has && Equals(CanonicalValue(key, oldValue), CanonicalValue(key, newValue))) continue;
            var kind = !had ? FastFlagDiffKind.Added : !has ? FastFlagDiffKind.Removed : FastFlagDiffKind.Modified;
            result.Add(new(key, kind, oldValue, newValue));
        }
        return result;
    }

    private static object? CanonicalValue(string key, object? value)
    {
        if (value is JsonElement el)
            value = el.ValueKind switch
            {
                JsonValueKind.Number => el.TryGetInt64(out var number) ? (object)number : el.GetDouble(),
                JsonValueKind.True or JsonValueKind.False => el.GetBoolean(),
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => el
            };
        if (value is ulong ul && ul <= long.MaxValue) return (long)ul;
        if (value is byte or sbyte or ushort or short or uint or int) return Convert.ToInt64(value);
        return value is null ? null : FastFlagManager.Normalize(key, value);
    }

    private sealed record SnapshotData(string Label, DateTimeOffset CreatedAtUtc, JsonElement Flags);

    public async Task<FastFlagSnapshot> CreateSnapshotAsync(string label, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        string id = Guid.NewGuid().ToString("N");
        string path = Path.Combine(snapshotsDirectory, id + ".json");
        var data = new SnapshotData(label.Trim(), DateTimeOffset.UtcNow, JsonSerializer.SerializeToElement(manager.Flags));
        await CrossProcessFileLock.AtomicWriteAsync(path,
            (temp, token) => File.WriteAllTextAsync(temp, JsonSerializer.Serialize(data), token), ct: ct).ConfigureAwait(false);
        return Describe(path, data);
    }

    public async Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        if (!Guid.TryParseExact(snapshotId, "N", out var id)) throw new ArgumentException("Invalid snapshot ID.", nameof(snapshotId));
        var data = await ReadSnapshotAsync(Path.Combine(snapshotsDirectory, id.ToString("N") + ".json"), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        manager.RestoreFromJson(data.Flags.GetRawText());
    }

    public Task<bool> DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParseExact(snapshotId, "N", out var id))
            throw new ArgumentException("Invalid snapshot ID.", nameof(snapshotId));

        string path = Path.Combine(snapshotsDirectory, id.ToString("N") + ".json");
        if (!File.Exists(path)) return Task.FromResult(false);
        File.Delete(path);
        return Task.FromResult(true);
    }

    public async Task<IReadOnlyList<FastFlagSnapshot>> ListSnapshotsAsync(CancellationToken ct = default)
    {
        var result = new List<FastFlagSnapshot>();
        if (!Directory.Exists(snapshotsDirectory)) return result;
        foreach (var path in Directory.EnumerateFiles(snapshotsDirectory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _)) continue;
            try { result.Add(Describe(path, await ReadSnapshotAsync(path, ct).ConfigureAwait(false))); }
            catch (JsonException) { }
            catch (FileNotFoundException) { }
            catch (InvalidDataException) { }
        }
        return result.OrderByDescending(x => x.CreatedAtUtc).ToList();
    }

    private static async Task<SnapshotData> ReadSnapshotAsync(string path, CancellationToken ct)
    {
        var data = JsonSerializer.Deserialize<SnapshotData>(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
        if (string.IsNullOrWhiteSpace(data?.Label) || data.Flags.ValueKind != JsonValueKind.Object ||
            data.Flags.EnumerateObject().Any(p => string.IsNullOrWhiteSpace(p.Name) ||
                p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Null))
            throw new InvalidDataException("Invalid FastFlag snapshot.");
        return data;
    }

    private static FastFlagSnapshot Describe(string path, SnapshotData data) =>
        new(Path.GetFileNameWithoutExtension(path), data.Label, data.CreatedAtUtc,
            data.Flags.EnumerateObject().Count(), path);
}
