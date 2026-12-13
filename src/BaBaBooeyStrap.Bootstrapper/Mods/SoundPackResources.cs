using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Bootstrapper.Mods;

public sealed record SoundPackMetadata(
    SoundPackPreset Preset,
    string DisplayName,
    string Description,
    string? ResourceName,
    IReadOnlyList<string> TargetRelativePaths,
    long ByteLength,
    bool HasPreviewAudio);

public static class SoundPackResources
{
    private static readonly IReadOnlyDictionary<SoundPackPreset, string[]> Targets =
        new Dictionary<SoundPackPreset, string[]>
        {
            [SoundPackPreset.OldJump] = ["action_jump.mp3"],
            [SoundPackPreset.OldWalk] = ["action_footsteps_plastic.mp3"],
            [SoundPackPreset.OldGetUp] = ["action_get_up.mp3"],
            [SoundPackPreset.Empty] = ["action_jump.mp3", "action_footsteps_plastic.mp3", "action_get_up.mp3"]
        };

    private static readonly Lazy<IReadOnlyList<SoundPackMetadata>> AllPresets = new(BuildAvailablePresets);

    public static IReadOnlyList<SoundPackMetadata> GetAvailablePresets() => AllPresets.Value;

    public static SoundPackMetadata GetMetadata(SoundPackPreset preset)
    {
        if (!Enum.IsDefined(preset))
            throw new ArgumentOutOfRangeException(nameof(preset));

        return AllPresets.Value.First(m => m.Preset == preset);
    }

    public static bool TryOpenPreview(SoundPackPreset preset, out Stream? stream)
    {
        if (!Targets.ContainsKey(preset))
        {
            stream = null;
            return false;
        }

        string resourceName = GetResourceName(preset);
        stream = typeof(SoundPackResources).Assembly.GetManifestResourceStream(resourceName);
        return stream is not null;
    }

    public static Stream OpenPreview(SoundPackPreset preset)
    {
        if (!Targets.ContainsKey(preset)) throw new ArgumentOutOfRangeException(nameof(preset));
        string resourceName = GetResourceName(preset);
        return typeof(SoundPackResources).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new FileNotFoundException($"Missing embedded sound '{preset}'.");
    }

    public static void Materialize(SoundPackPreset preset, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ModPackService.RequirePlainPath(destination);

        if (!Targets.TryGetValue(preset, out var targets)) return;

        string directory = Path.Combine(destination, "content", "sounds");
        ModPackService.RequirePlainPath(directory);
        Directory.CreateDirectory(directory);

        foreach (var target in targets)
        {
            string targetPath = Path.Combine(directory, target);
            ModPackService.RequirePlainPath(targetPath);

            if (File.Exists(targetPath))
            {
                var attrs = File.GetAttributes(targetPath);
                if (attrs.HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Linked path is unsupported: {targetPath}");
                if (attrs.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(targetPath, attrs & ~FileAttributes.ReadOnly);
            }

            string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var source = OpenPreview(preset))
                using (var output = File.Create(tempPath))
                {
                    source.CopyTo(output);
                }

                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }
    }

    public static void ApplySoundPack(SoundPackPreset preset, string destination)
        => Materialize(preset, destination);

    private static string GetResourceName(SoundPackPreset preset)
    {
        var assembly = typeof(SoundPackResources).Assembly;
        return $"{assembly.GetName().Name}.Resources.Mods.Sounds.{preset}.mp3";
    }

    private static IReadOnlyList<SoundPackMetadata> BuildAvailablePresets()
    {
        var list = new List<SoundPackMetadata>();
        foreach (var preset in Enum.GetValues<SoundPackPreset>())
        {
            list.Add(BuildMetadata(preset));
        }
        return list.AsReadOnly();
    }

    private static SoundPackMetadata BuildMetadata(SoundPackPreset preset)
    {
        (string displayName, string description) = preset switch
        {
            SoundPackPreset.Default => ("Default", "Use Roblox's default built-in sound effects."),
            SoundPackPreset.OldJump => ("Old Jump", "Restore classic Roblox jump sound (action_jump.mp3)."),
            SoundPackPreset.OldWalk => ("Old Walk", "Restore classic Roblox plastic footsteps sound (action_footsteps_plastic.mp3)."),
            SoundPackPreset.OldGetUp => ("Old Get Up", "Restore classic Roblox get-up sound (action_get_up.mp3)."),
            SoundPackPreset.Empty => ("Empty / Silent", "Replace jump, footsteps, and get-up sounds with silent audio."),
            SoundPackPreset.Custom => ("Custom", "Use custom audio files from the Modifications folder or mod packs."),
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };

        if (!Targets.TryGetValue(preset, out var targets))
        {
            return new SoundPackMetadata(
                preset,
                displayName,
                description,
                null,
                Array.Empty<string>(),
                0,
                false);
        }

        string resourceName = GetResourceName(preset);
        long byteLength = 0;
        using (var stream = typeof(SoundPackResources).Assembly.GetManifestResourceStream(resourceName))
        {
            if (stream is not null)
                byteLength = stream.Length;
        }

        string[] relativePaths = targets.Select(t => $"content/sounds/{t}").ToArray();
        return new SoundPackMetadata(
            preset,
            displayName,
            description,
            resourceName,
            relativePaths,
            byteLength,
            byteLength > 0);
    }
}
