using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Bootstrapper.Settings;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Profiles;
using BaBaBooeyStrap.Core.Storage;

namespace BaBaBooeyStrap.Bootstrapper.Profiles;

public sealed class ExperienceProfileService : IExperienceProfileService
{
    private readonly Func<Core.Models.Settings> _settings;
    private readonly string _flagsPath;
    private readonly IGlobalSettingsManager _global;
    private readonly string _flagsJournal;
    private readonly string _globalJournal;
    private readonly string _gate;

    public ExperienceProfileService(Func<Core.Models.Settings> settings, string clientSettingsPath,
        IGlobalSettingsManager globalSettingsManager, string stateDirectory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(clientSettingsPath);
        ArgumentNullException.ThrowIfNull(globalSettingsManager);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);

        _settings = settings;
        _flagsPath = Path.GetFullPath(clientSettingsPath);
        _global = globalSettingsManager;
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_flagsPath.ToUpperInvariant())));
        _flagsJournal = Path.Combine(stateDirectory, $"profile-flags-{id}.json");
        _globalJournal = Path.Combine(stateDirectory, "profile-global.json");
        _gate = Path.Combine(stateDirectory, "experience-profile");
    }

    public ExperienceProfile? ResolveForPlace(long placeId, long? universeId = null)
        => ResolveForPlace(_settings(), placeId, universeId);

    public static ExperienceProfile? ResolveForPlace(Core.Models.Settings settings, long placeId, long? universeId = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var profiles = settings.ExperienceProfiles;
        if (profiles == null || profiles.Count == 0) return null;

        return ((placeId > 0 ? profiles.FirstOrDefault(p => p?.PlaceId == placeId) : null) ??
            (universeId > 0 ? profiles.FirstOrDefault(p => p != null && p.UniverseId == universeId && p.PlaceId is null or <= 0) : null) ??
            profiles.FirstOrDefault(p => p != null && !string.IsNullOrWhiteSpace(settings.ActiveDefaultProfileId) &&
                string.Equals(p.Id, settings.ActiveDefaultProfileId, StringComparison.OrdinalIgnoreCase)))?.Clone();
    }

    private sealed record FileBackup(byte[]? Content, bool ReadOnly);

    // Serializes deployment and process startup, including other clients that share these files.
    public static async Task<IDisposable> BeginLaunchAsync(string stateDirectory, CancellationToken ct)
        => await CrossProcessFileLock.AcquireAsync(Path.Combine(stateDirectory, "profile-launch"),
            TimeSpan.FromMinutes(10), ct).ConfigureAwait(false);

    public static async Task RecoverGlobalAsync(string globalSettingsPath, string stateDirectory, CancellationToken ct = default)
    {
        if (!File.Exists(Path.Combine(stateDirectory, "profile-global.json"))) return;
        using var gate = await CrossProcessFileLock.AcquireAsync(Path.Combine(stateDirectory, "experience-profile"),
            TimeSpan.FromMinutes(2), ct).ConfigureAwait(false);
        RestoreFile(Path.Combine(stateDirectory, "profile-global.json"), globalSettingsPath);
    }

    public async Task RecoverAsync(CancellationToken ct = default)
    {
        using var gate = await CrossProcessFileLock.AcquireAsync(_gate, ct: ct).ConfigureAwait(false);
        Restore();
    }

    public async Task<AppliedProfileScope> ApplyPreLaunchAsync(ExperienceProfile profile, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var gate = await CrossProcessFileLock.AcquireAsync(_gate, ct: ct).ConfigureAwait(false);
        try
        {
            Restore();
            var manager = new FastFlagManager(_flagsPath);
            var previous = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (profile.FastFlagOverrides.Count > 0)
                {
                    var backup = Backup(_flagsPath, _flagsJournal);
                    if (backup.Content != null)
                    {
                        string raw = DecodeUtf8WithoutBom(backup.Content);
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            try
                            {
                                using var document = JsonDocument.Parse(raw,
                                    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                                if (document.RootElement.ValueKind == JsonValueKind.Object)
                                {
                                    manager.ImportJson(document.RootElement.GetRawText());
                                }
                            }
                            catch (JsonException)
                            {
                                // Treat corrupt pre-existing ClientAppSettings.json consistently with FastFlagManager.Load();
                                // backup.Content still retains the original bytes for Restore().
                            }
                        }
                    }
                    foreach (var (key, value) in profile.FastFlagOverrides)
                    {
                        previous[key] = manager.GetFlag(key);
                        manager.SetFlag(key, value);
                    }
                    if (backup.ReadOnly) SetReadOnly(_flagsPath, false);
                    manager.Save();
                }
                if (profile.ClientSettings is { HasOverrides: true } client)
                {
                    var backup = Backup(_global.FilePath, _globalJournal);
                    if (backup.ReadOnly) _global.ReadOnlyLocked = false;
                    _global.ApplyProfile(client);
                }
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                Restore();
                throw;
            }
            return new(profile.Clone(), previous, restoreSync: () =>
            {
                try { Restore(); }
                finally { gate.Dispose(); }
            });
        }
        catch
        {
            gate.Dispose();
            throw;
        }
    }

    private static string DecodeUtf8WithoutBom(byte[] bytes)
    {
        ReadOnlySpan<byte> utf8Bytes = bytes;
        ReadOnlySpan<byte> preamble = Encoding.UTF8.Preamble;
        if (utf8Bytes.StartsWith(preamble))
        {
            utf8Bytes = utf8Bytes[preamble.Length..];
        }

        return Encoding.UTF8.GetString(utf8Bytes).TrimStart('\uFEFF');
    }

    private static FileBackup Backup(string target, string journal)
    {
        ModPackService.RequirePlainPath(target);
        var backup = File.Exists(target) ?
            new FileBackup(File.ReadAllBytes(target), File.GetAttributes(target).HasFlag(FileAttributes.ReadOnly)) :
            new FileBackup(null, false);
        CrossProcessFileLock.AtomicWrite(journal, tmp => File.WriteAllText(tmp, JsonSerializer.Serialize(backup)));
        return backup;
    }

    private void Restore()
    {
        RestoreFile(_flagsJournal, _flagsPath);
        if (RestoreFile(_globalJournal, _global.FilePath))
        {
            if (File.Exists(_global.FilePath))
            {
                if (CanLoadXmlSafely(_global.FilePath))
                {
                    _global.Load();
                }
            }
            else
            {
                _global.RestoreBackupState(new GlobalSettingsBackup(false, null));
            }
        }
    }

    private static bool CanLoadXmlSafely(string xmlPath)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 5_000_000
            };

            using var stream = new FileStream(xmlPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = XmlReader.Create(stream, settings);
            _ = XDocument.Load(reader, LoadOptions.None);
            return true;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool RestoreFile(string journal, string target)
    {
        if (!File.Exists(journal)) return false;
        ModPackService.RequirePlainPath(target);
        FileBackup backup;
        try
        {
            string journalContent = File.ReadAllText(journal);
            if (string.IsNullOrWhiteSpace(journalContent))
                throw new InvalidDataException("Empty profile recovery journal.");
            backup = JsonSerializer.Deserialize<FileBackup>(journalContent)
                ?? throw new InvalidDataException("Invalid profile recovery journal.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            string quarantined = $"{journal}.corrupted.{DateTime.UtcNow:yyyyMMdd_HHmmss}.{Guid.NewGuid():N}.bak";
            try { File.Move(journal, quarantined, overwrite: true); } catch { }
            return false;
        }

        if (backup.Content == null)
        {
            if (File.Exists(target))
            {
                SetReadOnly(target, false);
                File.Delete(target);
            }
        }
        else
        {
            if (File.Exists(target)) SetReadOnly(target, false);
            CrossProcessFileLock.AtomicWrite(target, temp => File.WriteAllBytes(temp, backup.Content));
            if (backup.ReadOnly) SetReadOnly(target, true);
        }
        File.Delete(journal);
        return true;
    }

    private static void SetReadOnly(string path, bool readOnly)
    {
        var attrs = File.GetAttributes(path);
        File.SetAttributes(path, readOnly ? attrs | FileAttributes.ReadOnly : attrs & ~FileAttributes.ReadOnly);
    }
}
