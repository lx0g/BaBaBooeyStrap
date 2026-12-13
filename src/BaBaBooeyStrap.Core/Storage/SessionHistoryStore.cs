using System.Text.Json;
using BaBaBooeyStrap.Core.Logging;
using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public sealed class SessionHistoryStore(string? path = null) : ISessionHistoryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _path = path ?? Path.Combine(Paths.Base, "SessionHistory.json");

    public Task RecordSessionStartAsync(SessionHistoryEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(entry.SessionId);
        return UpdateAsync(entries =>
        {
            if (entries.Any(item => item.SessionId == entry.SessionId)) return false;
            entries.Add(entry);
            return true;
        }, ct);
    }

    public Task RecordSessionEndAsync(string sessionId, DateTimeOffset endUtc, CancellationToken ct = default) =>
        UpdateAsync(entries =>
        {
            var entry = entries.Find(item => item.SessionId == sessionId);
            if (entry is null || entry.EndedAtUtc.HasValue) return false;
            entry.EndedAtUtc = endUtc < entry.StartedAtUtc ? entry.StartedAtUtc : endUtc;
            return true;
        }, ct);

    public async Task<IReadOnlyList<SessionHistoryEntry>> GetRecentAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var guard = await CrossProcessFileLock.AcquireAsync(_path, ct: ct).ConfigureAwait(false);
        return (await ReadAsync(ct).ConfigureAwait(false)).OrderByDescending(e => e.StartedAtUtc).Take(limit).ToArray();
    }

    public Task RecordServerStartAsync(string sessionId, DateTimeOffset serverStart, CancellationToken ct = default) =>
        UpdateAsync(entries =>
        {
            var entry = entries.Find(item => item.SessionId == sessionId);
            if (entry is null || entry.ServerStartedAtUtc == serverStart) return false;
            entry.ServerStartedAtUtc = serverStart;
            return true;
        }, ct);

    private async Task UpdateAsync(Func<List<SessionHistoryEntry>, bool> change, CancellationToken ct)
    {
        await using var guard = await CrossProcessFileLock.AcquireAsync(_path, ct: ct).ConfigureAwait(false);
        var entries = await ReadAsync(ct).ConfigureAwait(false);
        if (!change(entries)) return;
        var recent = entries.OrderByDescending(e => e.StartedAtUtc).Take(500);
        var json = JsonSerializer.Serialize(recent, JsonOptions);
        await CrossProcessFileLock.AtomicWriteAsync(
            _path,
            (temp, innerCt) => File.WriteAllTextAsync(temp, json, innerCt),
            ct: ct).ConfigureAwait(false);
    }

    private async Task<List<SessionHistoryEntry>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(_path)) return [];

        string json;
        int retries = 10;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(_path)) return [];
                await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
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

        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<SessionHistoryEntry>>(json, JsonOptions);
            return entries?.Where(e => e is not null).ToList() ?? [];
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            string? backupPath = BackupCorruptedFile(_path);
            Logger.Current.Warn(
                "SessionHistoryStore",
                $"Corrupted session history file '{_path}' ({ex.Message}); backed up to '{backupPath ?? "none"}' and reset to empty.");
            return [];
        }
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
