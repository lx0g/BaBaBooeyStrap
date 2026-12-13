using System.Text.Json;
using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

/// <summary>
/// Persists named Roblox join links / targets as JSON in <see cref="Paths.TargetsFile"/>.
/// </summary>
public sealed class JoinTargetStore : IJoinTargetStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string FilePath { get; }
    public string? LastLoadError { get; private set; }
    public event Action<string>? OnCorruptionRecovered;

    public JoinTargetStore(string? filePath = null)
    {
        FilePath = !string.IsNullOrWhiteSpace(filePath)
            ? filePath
            : Paths.TargetsFile;
    }

    public IReadOnlyList<SavedJoinTarget> LoadAll()
    {
        using var fileLock = CrossProcessFileLock.Acquire(FilePath);
        return LoadAllUnlocked(out _);
    }

    public async Task<IReadOnlyList<SavedJoinTarget>> LoadAllAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (targets, _) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        return targets;
    }

    public void SaveAll(IEnumerable<SavedJoinTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        using var _ = CrossProcessFileLock.Acquire(FilePath);
        SaveAllUnlocked(targets.ToList());
    }

    public async Task SaveAllAsync(IEnumerable<SavedJoinTarget> targets, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ct.ThrowIfCancellationRequested();

        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        await SaveAllUnlockedAsync(targets.ToList(), ct).ConfigureAwait(false);
    }

    public void Upsert(SavedJoinTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);

        using var _ = CrossProcessFileLock.Acquire(FilePath);
        var list = LoadAllUnlocked(out bool hadCorruptError).ToList();
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to modify join targets store because '{FilePath}' failed to load: {LastLoadError}");
        }

        ApplyUpsert(list, target);
        SaveAllUnlocked(list);
    }

    public async Task UpsertAsync(SavedJoinTarget target, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ct.ThrowIfCancellationRequested();

        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (loaded, hadCorruptError) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to modify join targets store because '{FilePath}' failed to load: {LastLoadError}");
        }

        var list = loaded.ToList();
        ApplyUpsert(list, target);
        await SaveAllUnlockedAsync(list, ct).ConfigureAwait(false);
    }

    public bool Delete(Guid id)
    {
        using var _ = CrossProcessFileLock.Acquire(FilePath);
        var list = LoadAllUnlocked(out bool hadCorruptError).ToList();
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to delete from join targets store because '{FilePath}' failed to load: {LastLoadError}");
        }

        var removed = list.RemoveAll(t => t.Id == id) > 0;
        if (removed)
        {
            SaveAllUnlocked(list);
        }

        return removed;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (loaded, hadCorruptError) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to delete from join targets store because '{FilePath}' failed to load: {LastLoadError}");
        }

        var list = loaded.ToList();
        var removed = list.RemoveAll(t => t.Id == id) > 0;
        if (removed)
        {
            await SaveAllUnlockedAsync(list, ct).ConfigureAwait(false);
        }

        return removed;
    }

    private static void ApplyUpsert(List<SavedJoinTarget> list, SavedJoinTarget target)
    {
        var index = list.FindIndex(t => t.Id == target.Id);
        if (index >= 0)
        {
            list[index] = target;
        }
        else
        {
            list.Add(target);
        }
    }

    private IReadOnlyList<SavedJoinTarget> LoadAllUnlocked(out bool hadCorruptError)
    {
        hadCorruptError = false;
        if (!File.Exists(FilePath))
        {
            return [];
        }

        string json;
        int retries = 10;
        while (true)
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                json = reader.ReadToEnd();
                break;
            }
            catch (IOException) when (retries > 0)
            {
                retries--;
                CrossProcessFileLock.WaitSync(15 + Random.Shared.Next(0, 10));
            }
        }

        return DeserializeTargets(json, out hadCorruptError);
    }

    private async Task<(IReadOnlyList<SavedJoinTarget> Targets, bool HadCorruptError)> LoadAllUnlockedAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath))
        {
            return ([], false);
        }

        string json;
        int retries = 10;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(FilePath)) return ([], false);
                await using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream);
                json = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                break;
            }
            catch (IOException) when (retries > 0)
            {
                retries--;
                await Task.Delay(15 + Random.Shared.Next(0, 10), ct).ConfigureAwait(false);
            }
        }

        var targets = DeserializeTargets(json, out bool hadCorruptError);
        return (targets, hadCorruptError);
    }

    private IReadOnlyList<SavedJoinTarget> DeserializeTargets(string json, out bool hadCorruptError)
    {
        hadCorruptError = false;
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            LastLoadError = null;
            return JsonSerializer.Deserialize<List<SavedJoinTarget>>(json, JsonOptions) ?? [];
        }
        catch (JsonException ex)
        {
            hadCorruptError = true;
            LastLoadError = ex.Message;
            string? backupPath = BackupCorruptedFile(FilePath);
            if (!string.IsNullOrWhiteSpace(backupPath))
            {
                OnCorruptionRecovered?.Invoke(backupPath);
            }
            return [];
        }
    }

    private void SaveAllUnlocked(List<SavedJoinTarget> list)
    {
        var json = JsonSerializer.Serialize(list, JsonOptions);
        CrossProcessFileLock.AtomicWrite(FilePath, tempPath => File.WriteAllText(tempPath, json));
    }

    private async Task SaveAllUnlockedAsync(List<SavedJoinTarget> list, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(list, JsonOptions);
        await CrossProcessFileLock.AtomicWriteAsync(
            FilePath,
            (tempPath, innerCt) => File.WriteAllTextAsync(tempPath, json, innerCt),
            ct: ct).ConfigureAwait(false);
    }

    private static string? BackupCorruptedFile(string filePath)
    {
        string uniqueSuffix = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..8]}";
        string backupPath = $"{filePath}.corrupted.{uniqueSuffix}.bak";
        try
        {
            if (!File.Exists(filePath)) return null;
            File.Move(filePath, backupPath, overwrite: false);
            return File.Exists(backupPath) ? backupPath : null;
        }
        catch
        {
            try
            {
                File.Copy(filePath, backupPath, overwrite: false);
                return File.Exists(backupPath) ? backupPath : null;
            }
            catch
            {
                return null;
            }
        }
    }
}
