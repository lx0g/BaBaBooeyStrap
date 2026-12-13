using System.Security.Cryptography;
using System.Text.Json;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Mods;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Bootstrapper.Mods;

public sealed class ModPackService(string packsDirectory, string generatedOverlayDirectory,
    Func<SoundPackPreset>? selectedSoundPack = null) : IModPackService
{
    private static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions MetadataJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
    };

    internal static bool IsAsset(string relativePath)
    {
        var rel = relativePath.Replace('\\', '/');
        var ext = Path.GetExtension(rel).ToLowerInvariant();
        if (rel.StartsWith("content/sounds/", StringComparison.OrdinalIgnoreCase))
            return ext is ".mp3" or ".ogg" or ".wav";
        if (rel.StartsWith("content/fonts/", StringComparison.OrdinalIgnoreCase))
            return ext is ".ttf" or ".otf" or ".ttc";
        if (rel.StartsWith("content/textures/", StringComparison.OrdinalIgnoreCase))
            return ext is ".png" or ".jpg" or ".jpeg" or ".dds" or ".cur";
        if (rel.StartsWith("content/sky/", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("PlatformContent/pc/textures/", StringComparison.OrdinalIgnoreCase) ||
            rel.StartsWith("ExtraContent/textures/", StringComparison.OrdinalIgnoreCase))
            return ext is ".png" or ".jpg" or ".jpeg" or ".dds";
        if (rel.StartsWith("ExtraContent/places/", StringComparison.OrdinalIgnoreCase))
            return ext is ".rbxl";
        return false;
    }

    internal static void RequirePlainPath(string path)
    {
        string? part = Path.GetFullPath(path);
        while (part != null)
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Linked path is unsupported: {part}");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            part = Path.GetDirectoryName(part);
        }
    }

    private sealed record Metadata(string? Name, string? Version, string? Author, string? Description);

    public async Task<IReadOnlyList<ModPackInfo>> DiscoverPacksAsync(CancellationToken ct = default)
    {
        var packs = new List<ModPackInfo>();
        RequirePlainPath(packsDirectory);
        if (!Directory.Exists(packsDirectory)) return packs;
        foreach (var root in Directory.EnumerateDirectories(packsDirectory).Order(Comparer))
        {
            ct.ThrowIfCancellationRequested();
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) continue;
            string id = Path.GetFileName(root);
            string metadata = Path.Combine(root, "pack.json");
            RequirePlainPath(metadata);
            Metadata? info = null;
            if (File.Exists(metadata))
            {
                string metadataText = await File.ReadAllTextAsync(metadata, ct).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(metadataText))
                {
                    try
                    {
                        info = JsonSerializer.Deserialize<Metadata>(metadataText, MetadataJsonOptions);
                    }
                    catch (JsonException)
                    {
                        info = null;
                    }
                }
            }
            long size = 0;
            var hashes = new SortedDictionary<string, string>(Comparer);
            foreach (var file in Directory.EnumerateFiles(root, "*", Recursive))
            {
                ct.ThrowIfCancellationRequested();
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (!IsAsset(rel) || !ModOverlayEngine.TryResolveContainedPath(root, rel, out _)) continue;
                RequirePlainPath(file);
                using var stream = File.OpenRead(file);
                size += stream.Length;
                hashes.Add(rel, Convert.ToHexString(await MD5.HashDataAsync(stream, ct).ConfigureAwait(false)));
            }
            packs.Add(new(id, info?.Name ?? id, info?.Version ?? "", info?.Author ?? "",
                info?.Description ?? "", root, hashes.Keys.ToArray(), hashes, size));
        }
        return packs;
    }

    private async Task<Dictionary<string, List<ModPackInfo>>> ResolveFilesAsync(
        IEnumerable<ModPackConfig> configs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(configs);

        var files = new Dictionary<string, List<ModPackInfo>>(Comparer);
        var ordered = configs
            .Where(c => c is not null && c.Enabled && !string.IsNullOrWhiteSpace(c.Id))
            .OrderBy(c => c.Priority)
            .GroupBy(c => c.Id, Comparer)
            .Select(g => g.Last())
            .OrderBy(c => c.Priority)
            .ToArray();
        if (ordered.Length == 0) return files;
        var packs = (await DiscoverPacksAsync(ct).ConfigureAwait(false)).ToDictionary(p => p.Id, Comparer);
        foreach (var config in ordered)
        {
            if (!packs.TryGetValue(config.Id, out var pack))
                throw new DirectoryNotFoundException($"Enabled mod pack '{config.Id}' was not found.");
            foreach (var rel in pack.RelativeFiles)
            {
                if (!files.TryGetValue(rel, out var list)) files.Add(rel, list = []);
                list.Add(pack);
            }
        }
        return files;
    }

    public async Task<IReadOnlyList<ModConflict>> DetectConflictsAsync(IEnumerable<ModPackConfig> orderedEnabledPacks,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orderedEnabledPacks);
        var files = await ResolveFilesAsync(orderedEnabledPacks, ct).ConfigureAwait(false);
        return files.Where(k => k.Value.Count > 1).Select(pair =>
        {
            var winner = pair.Value[^1];
            return new ModConflict(pair.Key, winner.Id, winner.Name, pair.Value.SkipLast(1).Select(p => p.Id).ToArray(),
                pair.Value.All(p => p.FileHashes[pair.Key] == winner.FileHashes[pair.Key]));
        }).OrderBy(c => c.RelativePath, Comparer).ToArray();
    }

    public async Task ApplyOrderedPacksAsync(IEnumerable<ModPackConfig> orderedEnabledPacks,
        IEnumerable<int> activeRobloxPids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(orderedEnabledPacks);
        ArgumentNullException.ThrowIfNull(activeRobloxPids);

        string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(generatedOverlayDirectory));
        RequirePlainPath(destination);
        using var gate = await CrossProcessFileLock.AcquireAsync(destination, ct: ct).ConfigureAwait(false);
        var files = await ResolveFilesAsync(orderedEnabledPacks, ct).ConfigureAwait(false);
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string old = destination + ".previous";
        RequirePlainPath(old);
        if (Directory.Exists(old) && !Directory.Exists(destination)) Directory.Move(old, destination);
        DeleteDirectoryForce(old);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var (rel, providers) in files)
            {
                ct.ThrowIfCancellationRequested();
                string source = Path.Combine(providers[^1].RootPath, rel);
                RequirePlainPath(source);
                string target = Path.Combine(staging, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                using var input = File.OpenRead(source);
                using var output = File.Create(target);
                await input.CopyToAsync(output, ct).ConfigureAwait(false);
            }
            SoundPackResources.Materialize(selectedSoundPack?.Invoke() ?? SoundPackPreset.Default, staging);
            if (await HaveSameAssetsAsync(staging, destination, ct).ConfigureAwait(false)) return;
            if (activeRobloxPids.Any(pid => pid > 0))
                throw new IOException("Close running Roblox clients before changing installed mod packs.");
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(destination)) Directory.Move(destination, old);
            try { Directory.Move(staging, destination); }
            catch
            {
                if (Directory.Exists(old)) Directory.Move(old, destination);
                throw;
            }
            DeleteDirectoryForce(old);
        }
        finally
        {
            DeleteDirectoryForce(staging);
        }
    }

    private static void DeleteDirectoryForce(string path)
    {
        if (!Directory.Exists(path)) return;
        foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attrs = File.GetAttributes(file);
                if (attrs.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }
        foreach (string dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attrs = File.GetAttributes(dir);
                if (attrs.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(dir, attrs & ~FileAttributes.ReadOnly);
            }
            catch { }
        }
        try
        {
            var rootAttrs = File.GetAttributes(path);
            if (rootAttrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(path, rootAttrs & ~FileAttributes.ReadOnly);
        }
        catch { }
        Directory.Delete(path, recursive: true);
    }

    private static async Task<bool> HaveSameAssetsAsync(string staging, string destination, CancellationToken ct)
    {
        var proposed = Directory.GetFiles(staging, "*", Recursive);
        if (!Directory.Exists(destination)) return proposed.Length == 0;
        if (proposed.Length != Directory.GetFiles(destination, "*", Recursive).Length) return false;
        foreach (string file in proposed)
        {
            var current = Path.Combine(destination, Path.GetRelativePath(staging, file));
            RequirePlainPath(current);
            if (!File.Exists(current)) return false;
            using var a = File.OpenRead(current);
            using var b = File.OpenRead(file);
            if (a.Length != b.Length) return false;
            var hashA = await SHA256.HashDataAsync(a, ct).ConfigureAwait(false);
            var hashB = await SHA256.HashDataAsync(b, ct).ConfigureAwait(false);
            if (!hashA.AsSpan().SequenceEqual(hashB)) return false;
        }
        return true;
    }
}
