using System.Security;
using System.Security.Cryptography;
using System.Xml.Linq;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Bootstrapper.Mods;

public enum PackageFileRestoreOutcome
{
    Restored,
    NotInPackage,
    CacheUnavailable
}

public record ModApplyResult(
    bool Success,
    int AppliedCount,
    int RestoredCount,
    IReadOnlyList<string> ManifestedFiles,
    string? ErrorMessage
);

public interface IModOverlayEngine
{
    Task<ModApplyResult> ApplyModificationsAsync(
        string modificationsFolder,
        string versionFolder,
        IReadOnlyList<string>? previousManifest = null,
        Func<string, string, Task>? packageFileRestorer = null,
        string robloxDomain = "www.roblox.com",
        CancellationToken ct = default);

    Task CleanModificationsAsync(
        string versionFolder,
        IEnumerable<string> manifestedFiles,
        CancellationToken ct = default);
}

public class ModOverlayEngine : IModOverlayEngine
{
    private const string BackupsFolderName = ".backups";

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public Task<ModApplyResult> ApplyModificationsAsync(
        string modificationsFolder,
        string versionFolder,
        IReadOnlyList<string>? previousManifest = null,
        Func<string, string, Task>? packageFileRestorer = null,
        string robloxDomain = "www.roblox.com",
        CancellationToken ct = default)
    {
        return ApplyModificationsCoreAsync(
            modificationsFolder,
            versionFolder,
            previousManifest,
            packageFileRestorer,
            packageFileRestorerWithOutcome: null,
            excludeClientSettings: false,
            robloxDomain,
            ct);
    }

    public Task<ModApplyResult> ApplyModificationsAsync(
        string modificationsFolder,
        string versionFolder,
        IReadOnlyList<string>? previousManifest,
        Func<string, string, Task<PackageFileRestoreOutcome>>? packageFileRestorerWithOutcome,
        bool excludeClientSettings = false,
        string robloxDomain = "www.roblox.com",
        CancellationToken ct = default,
        string? packOverlayFolder = null,
        IEnumerable<int>? activeRobloxPids = null)
    {
        return ApplyModificationsCoreAsync(
            modificationsFolder,
            versionFolder,
            previousManifest,
            packageFileRestorer: null,
            packageFileRestorerWithOutcome,
            excludeClientSettings,
            robloxDomain,
            ct,
            packOverlayFolder,
            activeRobloxPids);
    }

    private sealed record PlannedWrite(
        string RelativePath,
        string NormalizedRelativePath,
        FileInfo SourceFile,
        string DestinationPath,
        bool DestinationExists);

    private sealed record PlannedRemoval(
        string NormalizedRelativePath,
        string RelativeNativePath,
        string TargetFile);

    private async Task<ModApplyResult> ApplyModificationsCoreAsync(
        string modificationsFolder,
        string versionFolder,
        IReadOnlyList<string>? previousManifest,
        Func<string, string, Task>? packageFileRestorer,
        Func<string, string, Task<PackageFileRestoreOutcome>>? packageFileRestorerWithOutcome,
        bool excludeClientSettings,
        string robloxDomain,
        CancellationToken ct,
        string? packOverlayFolder = null,
        IEnumerable<int>? activeRobloxPids = null)
    {
        string? normalizedPackOverlay = string.IsNullOrWhiteSpace(packOverlayFolder)
            ? null
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(packOverlayFolder));
        using var packLock = normalizedPackOverlay == null ? null :
            await CrossProcessFileLock.AcquireAsync(normalizedPackOverlay, ct: ct).ConfigureAwait(false);
        bool hasModificationsDir = !string.IsNullOrWhiteSpace(modificationsFolder) && Directory.Exists(modificationsFolder);
        bool hasPackDir = normalizedPackOverlay != null && Directory.Exists(normalizedPackOverlay);
        bool hasPreviousManifest = previousManifest != null && previousManifest.Count > 0;

        if (!hasModificationsDir && !hasPackDir && (!hasPreviousManifest || !Directory.Exists(versionFolder)))
        {
            return new ModApplyResult(true, 0, 0, Array.Empty<string>(), null);
        }

        string fullModificationsDir = string.IsNullOrWhiteSpace(modificationsFolder)
            ? string.Empty
            : Path.GetFullPath(modificationsFolder);
        string fullVersionDir = Path.GetFullPath(versionFolder);

        if (HasReparsePointInPath(fullVersionDir) ||
            (!string.IsNullOrEmpty(fullModificationsDir) && HasReparsePointInPath(fullModificationsDir)) ||
            (hasPackDir && HasReparsePointInPath(normalizedPackOverlay!)))
        {
            return new ModApplyResult(false, 0, 0, Array.Empty<string>(), "Refused mod overlay on reparse point / symlink path.");
        }

        var currentManifestedFiles = new List<string>();
        int appliedCount = 0;
        int restoredCount = 0;
        string versionFolderKey = GetVersionBackupKey(fullVersionDir);
        var previousSet = hasPreviousManifest
            ? new HashSet<string>(previousManifest!, StringComparer.OrdinalIgnoreCase)
            : null;

        try
        {
            var plannedWrites = new List<PlannedWrite>();
            var unchangedManifestedFiles = new List<string>();

            if (hasModificationsDir || hasPackDir)
            {
                var enumOptions = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var root in new[] { fullModificationsDir, normalizedPackOverlay })
                {
                    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                    ModPackService.RequirePlainPath(root);
                    foreach (var source in new DirectoryInfo(root).EnumerateFiles("*", enumOptions))
                    {
                        var rel = Path.GetRelativePath(root, source.FullName);
                        if (string.Equals(root, normalizedPackOverlay, StringComparison.OrdinalIgnoreCase) &&
                            !ModPackService.IsAsset(rel))
                        {
                            continue;
                        }
                        files[rel] = source;
                    }
                }

                foreach (var (relativePath, file) in files)
                {
                    ct.ThrowIfCancellationRequested();

                    ModPackService.RequirePlainPath(file.FullName);
                    string normalizedRel = relativePath.Replace('\\', '/');

                    // 0. Exclude internal mod backup cache and (optionally) ClientSettings owned by FastFlagManager
                    if (normalizedRel.StartsWith(BackupsFolderName + "/", StringComparison.OrdinalIgnoreCase) ||
                        normalizedRel.Equals(BackupsFolderName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (excludeClientSettings &&
                        normalizedRel.Equals("ClientSettings/ClientAppSettings.json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // 1. Exclude README.txt and .lock files
                    if (file.Name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) ||
                        file.Extension.Equals(".lock", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // 2. Exclude reserved device names (Windows treats everything before the first dot as the device stem)
                    if (IsReservedDeviceFileName(file.Name))
                    {
                        continue;
                    }

                    // 3. Exclude dangerous avatar mesh files
                    if (IsDangerousAvatarMesh(normalizedRel))
                    {
                        continue;
                    }

                    if (!TryResolveContainedPath(fullVersionDir, relativePath, out string destinationPath) ||
                        HasReparsePointAncestor(fullVersionDir, destinationPath))
                    {
                        continue;
                    }

                    bool destExists = File.Exists(destinationPath);
                    if (destExists)
                    {
                        var attr = File.GetAttributes(destinationPath);
                        if (attr.HasFlag(FileAttributes.ReparsePoint))
                        {
                            continue;
                        }

                        // 5. MD5 check to skip identical redundant writes (null never matches null)
                        string? srcHash = ComputeFileMd5(file.FullName);
                        string? dstHash = ComputeFileMd5(destinationPath);
                        if (srcHash != null && srcHash == dstHash)
                        {
                            unchangedManifestedFiles.Add(normalizedRel);
                            continue;
                        }
                    }

                    plannedWrites.Add(new PlannedWrite(relativePath, normalizedRel, file, destinationPath, destExists));
                }
            }

            var plannedRemovals = new List<PlannedRemoval>();
            if (hasPreviousManifest)
            {
                var projectedManifest = new HashSet<string>(unchangedManifestedFiles, StringComparer.OrdinalIgnoreCase);
                foreach (var w in plannedWrites)
                {
                    projectedManifest.Add(w.NormalizedRelativePath);
                }

                var removedFiles = previousManifest!.Except(projectedManifest, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (string removed in removedFiles)
                {
                    ct.ThrowIfCancellationRequested();

                    if (excludeClientSettings &&
                        removed.Equals("ClientSettings/ClientAppSettings.json", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string relNative = removed.Replace('/', Path.DirectorySeparatorChar);
                    if (!TryResolveContainedPath(fullVersionDir, relNative, out string targetFile) ||
                        HasReparsePointAncestor(fullVersionDir, targetFile))
                    {
                        continue;
                    }

                    plannedRemovals.Add(new PlannedRemoval(removed, relNative, targetFile));
                }
            }

            string appSettingsPath = Path.Combine(fullVersionDir, "AppSettings.xml");
            bool needsAppSettingsWrite = NeedsAppSettingsXmlWrite(appSettingsPath, robloxDomain);
            bool hasPendingMutations = plannedWrites.Count > 0 || plannedRemovals.Count > 0 || needsAppSettingsWrite;

            if (hasPendingMutations && activeRobloxPids != null && activeRobloxPids.Any(pid => pid > 0))
            {
                return new ModApplyResult(
                    false,
                    0,
                    0,
                    Array.Empty<string>(),
                    "Cannot modify or restore mod files while Roblox is running. Close running Roblox instances first.");
            }

            // Pre-check exclusive lock availability on ALL target files slated for mutation before touching anything
            foreach (var write in plannedWrites)
            {
                ct.ThrowIfCancellationRequested();
                if (write.DestinationExists && !TryProbeExclusiveAccess(write.DestinationPath))
                {
                    return new ModApplyResult(
                        false,
                        0,
                        0,
                        Array.Empty<string>(),
                        $"Cannot apply modifications because target file is locked by another process: {write.NormalizedRelativePath}");
                }
            }

            if (needsAppSettingsWrite && File.Exists(appSettingsPath) && !TryProbeExclusiveAccess(appSettingsPath))
            {
                return new ModApplyResult(
                    false,
                    0,
                    0,
                    Array.Empty<string>(),
                    "Cannot apply modifications because target file is locked by another process: AppSettings.xml");
            }

            foreach (var removal in plannedRemovals)
            {
                ct.ThrowIfCancellationRequested();
                if (File.Exists(removal.TargetFile) &&
                    !File.GetAttributes(removal.TargetFile).HasFlag(FileAttributes.ReparsePoint) &&
                    !TryProbeExclusiveAccess(removal.TargetFile))
                {
                    return new ModApplyResult(
                        false,
                        0,
                        0,
                        Array.Empty<string>(),
                        $"Cannot apply modifications because target file is locked by another process: {removal.NormalizedRelativePath}");
                }
            }

            // All pre-checks succeeded: apply mutations
            Directory.CreateDirectory(fullVersionDir);
            currentManifestedFiles.AddRange(unchangedManifestedFiles);

            foreach (var write in plannedWrites)
            {
                ct.ThrowIfCancellationRequested();

                string? destDir = Path.GetDirectoryName(write.DestinationPath);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                if (File.Exists(write.DestinationPath))
                {
                    var attr = File.GetAttributes(write.DestinationPath);
                    if (attr.HasFlag(FileAttributes.ReparsePoint))
                    {
                        continue;
                    }
                    if (attr.HasFlag(FileAttributes.ReadOnly))
                    {
                        File.SetAttributes(write.DestinationPath, attr & ~FileAttributes.ReadOnly);
                    }

                    // Backup original file before overwriting if not already manifested by a previous mod run
                    if ((previousSet == null || !previousSet.Contains(write.NormalizedRelativePath)) &&
                        !write.NormalizedRelativePath.Equals("AppSettings.xml", StringComparison.OrdinalIgnoreCase))
                    {
                        TryBackupOriginalFile(fullModificationsDir, versionFolderKey, write.RelativePath, write.DestinationPath);
                    }
                }

                write.SourceFile.CopyTo(write.DestinationPath, overwrite: true);
                currentManifestedFiles.Add(write.NormalizedRelativePath);
                appliedCount++;
            }

            // 6. Generate default AppSettings.xml in version directory when needed
            if (needsAppSettingsWrite)
            {
                EnsureAppSettingsXml(fullVersionDir, robloxDomain);
            }

            // 7. Mod Manifest Reconciliation: detect deleted mods
            foreach (var removal in plannedRemovals)
            {
                ct.ThrowIfCancellationRequested();

                if (!string.IsNullOrEmpty(fullModificationsDir) &&
                    TryRestoreFromBackup(fullModificationsDir, versionFolderKey, removal.RelativeNativePath, removal.TargetFile))
                {
                    restoredCount++;
                    continue;
                }

                var candidates = GetCandidatePackages(removal.NormalizedRelativePath);
                if (candidates.Count > 0 && packageFileRestorerWithOutcome != null)
                {
                    PackageFileRestoreOutcome outcome = PackageFileRestoreOutcome.NotInPackage;
                    bool unavailable = false;
                    foreach (var (pkg, pkgRel) in candidates)
                    {
                        outcome = await packageFileRestorerWithOutcome(pkg, pkgRel).ConfigureAwait(false);
                        if (outcome == PackageFileRestoreOutcome.Restored) break;
                        unavailable |= outcome == PackageFileRestoreOutcome.CacheUnavailable;
                    }
                    if (outcome != PackageFileRestoreOutcome.Restored && unavailable)
                        outcome = PackageFileRestoreOutcome.CacheUnavailable;

                    if (outcome == PackageFileRestoreOutcome.Restored)
                    {
                        restoredCount++;
                    }
                    else if (outcome == PackageFileRestoreOutcome.CacheUnavailable)
                    {
                        currentManifestedFiles.Add(removal.NormalizedRelativePath);
                    }
                    else if (outcome == PackageFileRestoreOutcome.NotInPackage && !IsProtectedCoreRootFile(removal.NormalizedRelativePath))
                    {
                        if (DeleteTargetFileIfExists(removal.TargetFile))
                        {
                            restoredCount++;
                        }
                    }
                }
                else if (candidates.Count > 0 && packageFileRestorer != null)
                {
                    bool existedBefore = File.Exists(removal.TargetFile);
                    string? hashBefore = existedBefore ? ComputeFileMd5(removal.TargetFile) : null;
                    DateTime? writeBefore = existedBefore ? File.GetLastWriteTimeUtc(removal.TargetFile) : null;
                    bool restored = false;

                    foreach (var (pkg, pkgRel) in candidates)
                    {
                        await packageFileRestorer(pkg, pkgRel).ConfigureAwait(false);
                        bool existsNow = File.Exists(removal.TargetFile);
                        if ((!existedBefore && existsNow) ||
                            (existsNow && (ComputeFileMd5(removal.TargetFile) != hashBefore ||
                                           File.GetLastWriteTimeUtc(removal.TargetFile) != writeBefore)))
                        {
                            restored = true;
                            break;
                        }
                    }

                    if (restored)
                    {
                        restoredCount++;
                    }
                }
                else if (!IsProtectedCoreRootFile(removal.NormalizedRelativePath))
                {
                    if (DeleteTargetFileIfExists(removal.TargetFile))
                    {
                        restoredCount++;
                    }
                }
            }

            return new ModApplyResult(true, appliedCount, restoredCount, currentManifestedFiles, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ModApplyResult(false, appliedCount, restoredCount, currentManifestedFiles, ex.Message);
        }
    }

    private static string GetVersionBackupKey(string versionFolder)
    {
        string trimmed = Path.TrimEndingDirectorySeparator(versionFolder);
        string key = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(key) ? "default" : key;
    }

    private static void TryBackupOriginalFile(
        string modificationsFolder,
        string versionFolderKey,
        string relativePath,
        string originalTargetFile)
    {
        if (string.IsNullOrWhiteSpace(modificationsFolder)) return;
        try
        {
            string backupRoot = Path.Combine(modificationsFolder, BackupsFolderName, versionFolderKey);
            if (!TryResolveContainedPath(backupRoot, relativePath, out string backupPath) ||
                File.Exists(backupPath))
            {
                return;
            }
            ModPackService.RequirePlainPath(backupPath);

            string? backupDir = Path.GetDirectoryName(backupPath);
            if (!string.IsNullOrEmpty(backupDir))
            {
                Directory.CreateDirectory(backupDir);
            }

            File.Copy(originalTargetFile, backupPath, overwrite: false);
        }
        catch
        {
            // Backup is best-effort; package cache fallback still applies
        }
    }

    private static bool TryRestoreFromBackup(
        string modificationsFolder,
        string versionFolderKey,
        string relativeNativePath,
        string targetFile)
    {
        try
        {
            string backupRoot = Path.Combine(modificationsFolder, BackupsFolderName, versionFolderKey);
            if (!TryResolveContainedPath(backupRoot, relativeNativePath, out string backupPath) ||
                !File.Exists(backupPath))
            {
                return false;
            }

            ModPackService.RequirePlainPath(backupPath);

            string? targetDir = Path.GetDirectoryName(targetFile);
            if (!string.IsNullOrEmpty(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            if (File.Exists(targetFile))
            {
                var attr = File.GetAttributes(targetFile);
                if (attr.HasFlag(FileAttributes.ReparsePoint))
                {
                    return false;
                }
                if (attr.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(targetFile, attr & ~FileAttributes.ReadOnly);
                }
            }

            File.Copy(backupPath, targetFile, overwrite: true);
            File.Delete(backupPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool DeleteTargetFileIfExists(string targetFile)
    {
        if (!File.Exists(targetFile)) return false;

        try
        {
            var attr = File.GetAttributes(targetFile);
            if (attr.HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }
            if (attr.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(targetFile, attr & ~FileAttributes.ReadOnly);
            }
            File.Delete(targetFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task CleanModificationsAsync(
        string versionFolder,
        IEnumerable<string> manifestedFiles,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        CleanModifications(versionFolder, manifestedFiles);
        return Task.CompletedTask;
    }

    public static List<string> ApplyModifications(string modificationsFolder, string versionFolder)
    {
        var manifested = new List<string>();
        if (string.IsNullOrWhiteSpace(modificationsFolder) || !Directory.Exists(modificationsFolder)) return manifested;

        string fullMods = Path.GetFullPath(modificationsFolder);
        string fullVersion = Path.GetFullPath(versionFolder);
        if (HasReparsePointInPath(fullMods) || HasReparsePointInPath(fullVersion)) return manifested;

        Directory.CreateDirectory(fullVersion);
        var modDir = new DirectoryInfo(fullMods);
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        var files = modDir.GetFiles("*", enumOptions);

        foreach (var file in files)
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                HasReparsePointAncestor(fullMods, file.FullName))
            {
                continue;
            }

            string relativePath = Path.GetRelativePath(fullMods, file.FullName);
            string normalizedRel = relativePath.Replace('\\', '/');

            if (normalizedRel.StartsWith(BackupsFolderName + "/", StringComparison.OrdinalIgnoreCase) ||
                normalizedRel.Equals(BackupsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (file.Name.Equals("README.txt", StringComparison.OrdinalIgnoreCase) ||
                file.Extension.Equals(".lock", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (IsReservedDeviceFileName(file.Name))
            {
                continue;
            }

            if (IsDangerousAvatarMesh(normalizedRel))
            {
                continue;
            }

            if (!TryResolveContainedPath(fullVersion, relativePath, out string destinationPath) ||
                HasReparsePointAncestor(fullVersion, destinationPath))
            {
                continue;
            }

            string? destDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(destDir))
            {
                Directory.CreateDirectory(destDir);
            }

            if (File.Exists(destinationPath))
            {
                var attr = File.GetAttributes(destinationPath);
                if (attr.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }
                if (attr.HasFlag(FileAttributes.ReadOnly))
                {
                    File.SetAttributes(destinationPath, attr & ~FileAttributes.ReadOnly);
                }
            }

            file.CopyTo(destinationPath, overwrite: true);
            manifested.Add(normalizedRel);
        }

        return manifested;
    }

    public static void CleanModifications(string versionFolder, IEnumerable<string> manifestedFiles)
    {
        if (string.IsNullOrWhiteSpace(versionFolder) || !Directory.Exists(versionFolder)) return;

        string fullVersion = Path.GetFullPath(versionFolder);
        if (HasReparsePointInPath(fullVersion)) return;

        foreach (var relPath in manifestedFiles)
        {
            if (string.IsNullOrWhiteSpace(relPath)) continue;
            string relNative = relPath.Replace('/', Path.DirectorySeparatorChar);
            if (!TryResolveContainedPath(fullVersion, relNative, out string targetPath) ||
                HasReparsePointAncestor(fullVersion, targetPath))
            {
                continue;
            }

            DeleteTargetFileIfExists(targetPath);
        }
    }

    private static bool IsDangerousAvatarMesh(string relativePath)
    {
        if (!relativePath.EndsWith(".mesh", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string lower = relativePath.ToLowerInvariant();
        return lower.StartsWith("content/avatar/heads/") ||
               lower.StartsWith("content/avatar/compositing/") ||
               lower.StartsWith("content/avatar/meshes/");
    }

    public static void EnsureAppSettingsXml(string versionFolder, string robloxDomain = "www.roblox.com")
    {
        byte[] expectedBytes = BuildAppSettingsBytes(robloxDomain);
        string appSettingsPath = Path.Combine(versionFolder, "AppSettings.xml");

        if (File.Exists(appSettingsPath))
        {
            var attrs = File.GetAttributes(appSettingsPath);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(appSettingsPath, attrs & ~FileAttributes.ReadOnly);
            }
        }

        string tempPath = $"{appSettingsPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tempPath, expectedBytes);
            File.Move(tempPath, appSettingsPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
            throw;
        }
    }

    private static bool NeedsAppSettingsXmlWrite(string appSettingsPath, string robloxDomain)
    {
        if (!File.Exists(appSettingsPath)) return true;
        try
        {
            byte[] expected = BuildAppSettingsBytes(robloxDomain);
            byte[] actual = File.ReadAllBytes(appSettingsPath);
            return !actual.AsSpan().SequenceEqual(expected);
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static byte[] BuildAppSettingsBytes(string robloxDomain)
    {
        string domain = (robloxDomain ?? string.Empty).Trim();
        if (domain.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            domain = domain["https://".Length..];
        else if (domain.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            domain = domain["http://".Length..];
        domain = domain.TrimEnd('/');

        if (string.IsNullOrWhiteSpace(domain) ||
            domain.Equals("roblox.com", StringComparison.OrdinalIgnoreCase) ||
            Uri.CheckHostName(domain) == UriHostNameType.Unknown ||
            domain.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '&' or '"' or '\'' or '/' or '\\'))
        {
            domain = "www.roblox.com";
        }

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement("Settings",
                new XElement("ContentFolder", "content"),
                new XElement("BaseUrl", $"http://{domain}")));

        using var ms = new MemoryStream();
        doc.Save(ms);
        return ms.ToArray();
    }

    private static bool TryProbeExclusiveAccess(string path)
    {
        if (!File.Exists(path)) return true;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ComputeFileMd5(string filePath)
    {
        try
        {
            using var stream = File.OpenRead(filePath);
            byte[] hash = MD5.HashData(stream);
            return Convert.ToHexString(hash);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsReservedDeviceFileName(string fileName)
    {
        int dotIdx = fileName.IndexOf('.');
        string stem = (dotIdx >= 0 ? fileName[..dotIdx] : fileName).ToUpperInvariant();
        return ReservedDeviceNames.Contains(stem);
    }

    private static bool IsProtectedCoreRootFile(string normalizedRelativePath)
    {
        if (normalizedRelativePath.Contains('/', StringComparison.Ordinal)) return false;
        return normalizedRelativePath.Equals("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) ||
               normalizedRelativePath.Equals("RobloxStudioBeta.exe", StringComparison.OrdinalIgnoreCase) ||
               normalizedRelativePath.Equals("WebView2Loader.dll", StringComparison.OrdinalIgnoreCase) ||
               normalizedRelativePath.Equals("AppSettings.xml", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryResolveContainedPath(string baseDir, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relativePath)) return false;
        if (Path.IsPathRooted(relativePath) || relativePath.Contains(':') || relativePath.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        string fullBase = Path.GetFullPath(baseDir);
        string basePrefix = fullBase.EndsWith(Path.DirectorySeparatorChar)
            ? fullBase
            : fullBase + Path.DirectorySeparatorChar;
        string candidate = Path.GetFullPath(Path.Combine(fullBase, relativePath));
        if (!candidate.StartsWith(basePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static bool HasReparsePointInPath(string fullPath)
    {
        try
        {
            var dir = new DirectoryInfo(fullPath);
            while (dir != null)
            {
                if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
                dir = dir.Parent;
            }
        }
        catch { }
        return false;
    }

    private static bool HasReparsePointAncestor(string baseDir, string targetFullPath)
    {
        try
        {
            string trimmedBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar);
            string? current = Path.GetDirectoryName(Path.GetFullPath(targetFullPath));
            while (!string.IsNullOrEmpty(current) && current.Length >= trimmedBase.Length)
            {
                if (Directory.Exists(current) && new DirectoryInfo(current).Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return true;
                }
                if (string.Equals(current, trimmedBase, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                current = Path.GetDirectoryName(current);
            }
        }
        catch { }
        return false;
    }

    public static bool TryMapToPackage(string relativePath, out string? packageName, out string? relativeSubpath)
    {
        packageName = null;
        relativeSubpath = null;
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        if (relativePath.Contains(':') || relativePath.Contains("..", StringComparison.Ordinal)) return false;

        string norm = relativePath.Replace('/', '\\').TrimStart('\\');
        if (norm.Length == 0 || Path.IsPathRooted(norm)) return false;

        foreach (var (pkg, prefix) in PackageExtractor.PackageDirectoryMap
            .Where(kv => !string.IsNullOrEmpty(kv.Value))
            .OrderByDescending(kv => kv.Value.Length))
        {
            if (norm.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string sub = norm.Substring(prefix.Length).TrimStart('\\');
                if (sub.Length == 0) return false;
                packageName = pkg;
                relativeSubpath = sub;
                return true;
            }
        }

        packageName = "RobloxApp.zip";
        relativeSubpath = norm;
        return true;
    }

    public static IReadOnlyList<(string PackageName, string RelativeSubpath)> GetCandidatePackages(string relativePath)
    {
        if (!TryMapToPackage(relativePath, out string? primaryPkg, out string? sub) ||
            primaryPkg == null || sub == null)
        {
            return Array.Empty<(string, string)>();
        }

        if (PackageExtractor.PackageDirectoryMap.TryGetValue(primaryPkg, out string? prefix) &&
            prefix.Length > 0)
        {
            return [(primaryPkg, sub)];
        }

        var candidates = new List<(string PackageName, string RelativeSubpath)> { (primaryPkg, sub) };
        foreach (var (pkg, pkgPrefix) in PackageExtractor.PackageDirectoryMap)
        {
            if (pkgPrefix.Length == 0 && !string.Equals(pkg, primaryPkg, StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add((pkg, sub));
            }
        }
        return candidates;
    }
}
