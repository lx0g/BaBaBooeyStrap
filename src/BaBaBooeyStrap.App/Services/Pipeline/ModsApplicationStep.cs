using System.IO;
using System.Text;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Profiles;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.App.Services.Pipeline;

public sealed class ModsApplicationStep : IBootstrapPipelineStep
{
    private readonly IPaths _paths;
    private readonly IJsonManager<RobloxState> _robloxStateManager;
    private readonly ILogger _logger;

    public string StepName => "ModsApplication";

    public ModsApplicationStep(
        IPaths paths,
        IJsonManager<RobloxState> robloxStateManager,
        ILogger logger)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _robloxStateManager = robloxStateManager ?? throw new ArgumentNullException(nameof(robloxStateManager));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task ExecuteAsync(BootstrapPipelineContext context, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ct.ThrowIfCancellationRequested();

        string versionDir = context.TargetVersionDirectory;
        if (string.IsNullOrWhiteSpace(versionDir) || !Directory.Exists(versionDir) || context.DeferModsUntilLaunch)
        {
            return;
        }

        context.ReportStatus(LocalizationService.Instance.GetString("Str_Bootstrapper_StatusApplyingMods"));

        try
        {
            var appSettings = context.AppSettings;
            string versionClientSettings = Path.Combine(versionDir, "ClientSettings", "ClientAppSettings.json");
            string? packOverlay = null;
            if (!context.IsStudio && !context.IsTestMode)
            {
                var profiles = new ExperienceProfileService(() => appSettings, versionClientSettings,
                    new GlobalSettingsManager(_paths.RobloxGlobalSettings), _paths.Base);
                await profiles.RecoverAsync(ct).ConfigureAwait(false);
                packOverlay = Path.Combine(_paths.Base, "PackOverlay");
                var packService = new ModPackService(Path.Combine(_paths.Base, "ModPacks"), packOverlay,
                    () => context.ExperienceProfile?.PreferredSoundPack ?? appSettings.SelectedSoundPack);
                IEnumerable<ModPackConfig> selected = appSettings.ModPacks;
                if (context.ExperienceProfile?.EnabledModPackIds is { } ids)
                {
                    selected = ids.Select((id, i) => new ModPackConfig { Id = id, Priority = i });
                }
                await packService.ApplyOrderedPacksAsync(selected, context.ActiveRobloxPids, ct).ConfigureAwait(false);
            }
            if (appSettings.UseFastFlagManager)
            {
                string modClientSettings = _paths.GetClientSettingsPath();
                if (File.Exists(modClientSettings))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(versionClientSettings)!);
                    ClearReadOnlyAttribute(versionClientSettings);
                    string jsonContent = await File.ReadAllTextAsync(modClientSettings, Encoding.UTF8, ct).ConfigureAwait(false);
                    await File.WriteAllTextAsync(
                        versionClientSettings,
                        jsonContent,
                        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                        ct).ConfigureAwait(false);
                }
            }
            else if (File.Exists(versionClientSettings))
            {
                try
                {
                    ClearReadOnlyAttribute(versionClientSettings);
                    File.Delete(versionClientSettings);
                }
                catch (Exception ex)
                {
                    _logger.Warn("ModsApplicationStep", $"Failed to remove stale ClientAppSettings.json: {ex.Message}");
                }
            }

            var extractor = new PackageExtractor();
            var verifier = new PackageVerifier();
            string versionKey = Path.GetFileName(Path.TrimEndingDirectorySeparator(versionDir));
            var expectedHashes = context.IsStudio
                ? _robloxStateManager.Prop.Studio.PackageHashes
                : _robloxStateManager.Prop.Player.PackageHashes;

            async Task<PackageFileRestoreOutcome> RestorePackageFileAsync(string packageName, string packageRelativeFile)
            {
                bool IsCachedZipValid(string candidatePath, bool requireExpectedHash)
                {
                    if (!File.Exists(candidatePath))
                    {
                        return false;
                    }

                    string? expectedMd5 = null;
                    bool hasExpectedHash = expectedHashes != null
                        && expectedHashes.TryGetValue(packageName, out expectedMd5)
                        && !string.IsNullOrWhiteSpace(expectedMd5);

                    if (hasExpectedHash)
                    {
                        return verifier.VerifyFileMd5(candidatePath, expectedMd5!);
                    }

                    return !requireExpectedHash;
                }

                string? zipPath = null;
                string versionedZip = !string.IsNullOrWhiteSpace(versionKey)
                    ? Path.Combine(_paths.Downloads, versionKey, packageName)
                    : string.Empty;

                if (!string.IsNullOrEmpty(versionedZip) && IsCachedZipValid(versionedZip, requireExpectedHash: false))
                {
                    zipPath = versionedZip;
                }
                else
                {
                    string flatZip = Path.Combine(_paths.Downloads, packageName);
                    if (IsCachedZipValid(flatZip, requireExpectedHash: true))
                    {
                        zipPath = flatZip;
                    }
                }

                if (string.IsNullOrWhiteSpace(zipPath))
                {
                    _logger.Warn("ModsApplicationStep", $"Cannot restore '{packageName}/{packageRelativeFile}': cached package zip unavailable.");
                    return PackageFileRestoreOutcome.CacheUnavailable;
                }

                string relSubdir = PackageExtractor.PackageDirectoryMap.TryGetValue(packageName, out string? mapped)
                    ? mapped
                    : string.Empty;

                int extracted = await extractor.ExtractPackageWithCountAsync(
                    zipPath,
                    versionDir,
                    relSubdir,
                    [packageRelativeFile],
                    ct).ConfigureAwait(false);

                return extracted > 0
                    ? PackageFileRestoreOutcome.Restored
                    : PackageFileRestoreOutcome.NotInPackage;
            }

            var modEngine = new ModOverlayEngine();
            var modResult = await modEngine.ApplyModificationsAsync(
                _paths.Modifications,
                versionDir,
                _robloxStateManager.Prop.ModManifest,
                RestorePackageFileAsync,
                excludeClientSettings: true,
                robloxDomain: appSettings.RobloxDomain,
                ct: ct, packOverlayFolder: packOverlay).ConfigureAwait(false);

            if (modResult.Success)
            {
                _robloxStateManager.Prop.ModManifest = modResult.ManifestedFiles.ToList();
                _robloxStateManager.Save();
            }
            else throw new IOException(modResult.ErrorMessage ?? "Failed to apply modifications.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("ModsApplicationStep", $"Mod/FastFlag application error: {ex.Message}");
            context.FailureReason = ex.Message;
            context.FailureException = ex;
        }
    }

    private static void ClearReadOnlyAttribute(string path)
    {
        if (!File.Exists(path)) return;
        FileAttributes attr = File.GetAttributes(path);
        if (attr.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, attr & ~FileAttributes.ReadOnly);
        }
    }
}
