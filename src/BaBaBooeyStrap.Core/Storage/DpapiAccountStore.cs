using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public sealed class DpapiAccountStore : IDpapiAccountStore
{
    private const int MaxStoreFileBytes = 16 * 1024 * 1024;
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("BaBaBooeyStrap.AccountStore.v1");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _cacheLock = new();
    private Dictionary<long, RobloxAccount>? _metadataCache;
    private DateTime _cachedWriteTimeUtc;
    private long _cachedFileLength;
    private long _cachedAtTicks;

    public string FilePath { get; }
    public string? LastLoadError { get; private set; }
    public event Action<string>? OnCorruptionRecovered;

    public DpapiAccountStore(string? filePath = null)
    {
        FilePath = !string.IsNullOrWhiteSpace(filePath)
            ? filePath
            : Paths.AccountsFile;
    }

    public IReadOnlyList<RobloxAccount> LoadAll()
    {
        using var fileLock = CrossProcessFileLock.Acquire(FilePath);
        return LoadAllUnlocked(out _);
    }

    public async Task<IReadOnlyList<RobloxAccount>> LoadAllAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (accounts, _) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        return accounts;
    }

    public void SaveAll(IEnumerable<RobloxAccount> accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        using var _ = CrossProcessFileLock.Acquire(FilePath);
        SaveAllUnlocked(accounts.ToList());
    }

    public async Task SaveAllAsync(IEnumerable<RobloxAccount> accounts, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        await SaveAllUnlockedAsync(accounts.ToList(), ct).ConfigureAwait(false);
    }

    public RobloxAccount Upsert(RobloxAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        using var _ = CrossProcessFileLock.Acquire(FilePath);

        var list = LoadAllUnlocked(out bool hadCorruptError).ToList();
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to modify account store because existing store '{FilePath}' failed to load: {LastLoadError}");
        }

        ApplyUpsert(list, account);
        SaveAllUnlocked(list);
        return account;
    }

    public async Task<RobloxAccount> UpsertAsync(RobloxAccount account, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);

        var (loaded, hadCorruptError) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to modify account store because existing store '{FilePath}' failed to load: {LastLoadError}");
        }

        var list = loaded.ToList();
        ApplyUpsert(list, account);
        await SaveAllUnlockedAsync(list, ct).ConfigureAwait(false);
        return account;
    }

    public bool UpdateLastLaunchedAt(Guid id, DateTimeOffset timestamp)
    {
        using var fileLock = CrossProcessFileLock.Acquire(FilePath);
        var list = LoadAllUnlocked(out bool hadCorruptError).ToList();
        if (hadCorruptError)
        {
            return false;
        }

        int idx = list.FindIndex(a => a.Id == id);
        if (idx < 0)
        {
            return false;
        }

        list[idx].LastLaunchedAt = timestamp;
        SaveAllUnlocked(list);
        return true;
    }

    public async Task<bool> UpdateLastLaunchedAtAsync(Guid id, DateTimeOffset timestamp, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (loaded, hadCorruptError) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        if (hadCorruptError)
        {
            return false;
        }

        var list = loaded.ToList();
        int idx = list.FindIndex(a => a.Id == id);
        if (idx < 0)
        {
            return false;
        }

        list[idx].LastLaunchedAt = timestamp;
        await SaveAllUnlockedAsync(list, ct).ConfigureAwait(false);
        return true;
    }

    public RobloxAccount? GetById(Guid id)
    {
        using var fileLock = CrossProcessFileLock.Acquire(FilePath);
        return LoadAllUnlocked(out _).FirstOrDefault(a => a.Id == id);
    }

    public async Task<RobloxAccount?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
        var (loaded, _) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
        return loaded.FirstOrDefault(a => a.Id == id);
    }

    public RobloxAccount? GetMetadataByUserId(long userId)
    {
        if (userId <= 0) return null;

        if (TryGetCachedMetadata(userId, out var cachedResult, out bool cacheHit) && cacheHit)
        {
            return cachedResult;
        }

        IReadOnlyList<RobloxAccount> accounts;
        try
        {
            using var _ = CrossProcessFileLock.Acquire(FilePath);
            accounts = LoadAllUnlocked(out bool hadCorruptError);
            if (hadCorruptError) return null;
        }
        catch
        {
            return null;
        }

        var map = BuildAndStoreMetadataCache(accounts);
        return map.TryGetValue(userId, out var found) ? CloneMetadata(found) : null;
    }

    public async Task<RobloxAccount?> GetMetadataByUserIdAsync(long userId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (userId <= 0) return null;

        if (TryGetCachedMetadata(userId, out var cachedResult, out bool cacheHit) && cacheHit)
        {
            return cachedResult;
        }

        IReadOnlyList<RobloxAccount> accounts;
        try
        {
            await using var fileLock = await CrossProcessFileLock.AcquireAsync(FilePath, ct: ct).ConfigureAwait(false);
            var (loaded, hadCorruptError) = await LoadAllUnlockedAsync(ct).ConfigureAwait(false);
            if (hadCorruptError) return null;
            accounts = loaded;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }

        var map = BuildAndStoreMetadataCache(accounts);
        return map.TryGetValue(userId, out var found) ? CloneMetadata(found) : null;
    }

    public bool Delete(Guid id)
    {
        using var _ = CrossProcessFileLock.Acquire(FilePath);

        var list = LoadAllUnlocked(out bool hadCorruptError).ToList();
        if (hadCorruptError)
        {
            throw new InvalidOperationException(
                $"Refusing to delete from account store because existing store '{FilePath}' failed to load: {LastLoadError}");
        }

        bool removed = list.RemoveAll(a => a.Id == id) > 0;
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
                $"Refusing to delete from account store because existing store '{FilePath}' failed to load: {LastLoadError}");
        }

        var list = loaded.ToList();
        bool removed = list.RemoveAll(a => a.Id == id) > 0;
        if (removed)
        {
            await SaveAllUnlockedAsync(list, ct).ConfigureAwait(false);
        }
        return removed;
    }

    private bool TryGetCachedMetadata(long userId, out RobloxAccount? account, out bool cacheHit)
    {
        account = null;
        cacheHit = false;
        try
        {
            var info = new FileInfo(FilePath);
            if (!info.Exists)
            {
                cacheHit = true;
                return true;
            }

            long nowTicks = Environment.TickCount64;
            lock (_cacheLock)
            {
                if (_metadataCache != null &&
                    _cachedWriteTimeUtc == info.LastWriteTimeUtc &&
                    _cachedFileLength == info.Length &&
                    nowTicks - _cachedAtTicks < 2000)
                {
                    account = _metadataCache.TryGetValue(userId, out var cached) ? CloneMetadata(cached) : null;
                    cacheHit = true;
                    return true;
                }
            }
        }
        catch
        {
            account = null;
            cacheHit = true;
            return true;
        }

        return false;
    }

    private Dictionary<long, RobloxAccount> BuildAndStoreMetadataCache(IReadOnlyList<RobloxAccount> accounts)
    {
        var map = new Dictionary<long, RobloxAccount>();
        foreach (var acc in accounts)
        {
            if (acc.UserId > 0)
            {
                map[acc.UserId] = CloneMetadata(acc);
            }
        }

        try
        {
            var freshInfo = new FileInfo(FilePath);
            lock (_cacheLock)
            {
                _metadataCache = map;
                _cachedWriteTimeUtc = freshInfo.Exists ? freshInfo.LastWriteTimeUtc : DateTime.MinValue;
                _cachedFileLength = freshInfo.Exists ? freshInfo.Length : 0;
                _cachedAtTicks = Environment.TickCount64;
            }
        }
        catch { }

        return map;
    }

    private static void ApplyUpsert(List<RobloxAccount> list, RobloxAccount account)
    {
        if (account.IsPrimary)
        {
            foreach (var existing in list)
            {
                if (existing.Id != account.Id && !(account.UserId > 0 && existing.UserId == account.UserId))
                {
                    existing.IsPrimary = false;
                }
            }
        }

        int idx = list.FindIndex(a => a.Id == account.Id || (account.UserId > 0 && a.UserId == account.UserId));
        if (idx >= 0)
        {
            list[idx] = account;
        }
        else
        {
            list.Add(account);
        }
    }

    private IReadOnlyList<RobloxAccount> LoadAllUnlocked(out bool hadCorruptError)
    {
        hadCorruptError = false;
        if (!File.Exists(FilePath)) return [];

        byte[] bytes;
        int retries = 10;
        while (true)
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length > MaxStoreFileBytes)
                {
                    throw new InvalidDataException($"Account store exceeds maximum allowed size ({stream.Length} bytes).");
                }
                int expectedLen = (int)stream.Length;
                bytes = new byte[expectedLen];
                int totalRead = 0;
                while (totalRead < bytes.Length)
                {
                    int read = stream.Read(bytes, totalRead, bytes.Length - totalRead);
                    if (read == 0) break;
                    totalRead += read;
                }
                if (totalRead < bytes.Length)
                {
                    Array.Resize(ref bytes, totalRead);
                }
                break;
            }
            catch (IOException) when (retries > 0)
            {
                retries--;
                CrossProcessFileLock.WaitSync(15 + Random.Shared.Next(0, 10));
            }
        }

        return DecryptAndDeserialize(bytes, out hadCorruptError);
    }

    private async Task<(IReadOnlyList<RobloxAccount> Accounts, bool HadCorruptError)> LoadAllUnlockedAsync(CancellationToken ct)
    {
        if (!File.Exists(FilePath)) return ([], false);

        byte[] bytes;
        int retries = 10;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(FilePath)) return ([], false);
                await using var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
                if (stream.Length > MaxStoreFileBytes)
                {
                    throw new InvalidDataException($"Account store exceeds maximum allowed size ({stream.Length} bytes).");
                }
                int expectedLen = (int)stream.Length;
                bytes = new byte[expectedLen];
                int totalRead = 0;
                while (totalRead < bytes.Length)
                {
                    int read = await stream.ReadAsync(bytes.AsMemory(totalRead, bytes.Length - totalRead), ct).ConfigureAwait(false);
                    if (read == 0) break;
                    totalRead += read;
                }
                if (totalRead < bytes.Length)
                {
                    Array.Resize(ref bytes, totalRead);
                }
                break;
            }
            catch (IOException) when (retries > 0)
            {
                retries--;
                await Task.Delay(15 + Random.Shared.Next(0, 10), ct).ConfigureAwait(false);
            }
        }

        var accounts = DecryptAndDeserialize(bytes, out bool hadCorruptError);
        return (accounts, hadCorruptError);
    }

    private IReadOnlyList<RobloxAccount> DecryptAndDeserialize(byte[] bytes, out bool hadCorruptError)
    {
        hadCorruptError = false;
        if (bytes.Length == 0) return [];

        byte[]? plainBytes = null;
        try
        {
            try
            {
                plainBytes = ProtectedData.Unprotect(bytes, AppEntropy, DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException)
            {
                // Transparent fallback for legacy stores protected without app-specific entropy
                plainBytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            }

            string json = Encoding.UTF8.GetString(plainBytes);
            LastLoadError = null;
            return JsonSerializer.Deserialize<List<RobloxAccount>>(json, JsonOptions) ?? [];
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or InvalidDataException)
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
        finally
        {
            if (plainBytes != null)
            {
                CryptographicOperations.ZeroMemory(plainBytes);
            }
        }
    }

    private void SaveAllUnlocked(List<RobloxAccount> accounts)
    {
        byte[] encryptedBytes = ProtectAccounts(accounts);

        CrossProcessFileLock.AtomicWrite(FilePath, tempPath =>
        {
            File.WriteAllBytes(tempPath, encryptedBytes);
            TryApplyCurrentUserAcl(tempPath);
        });
        TryApplyCurrentUserAcl(FilePath);

        lock (_cacheLock)
        {
            _metadataCache = null;
        }
    }

    private async Task SaveAllUnlockedAsync(List<RobloxAccount> accounts, CancellationToken ct)
    {
        byte[] encryptedBytes = ProtectAccounts(accounts);

        await CrossProcessFileLock.AtomicWriteAsync(
            FilePath,
            async (tempPath, innerCt) =>
            {
                await File.WriteAllBytesAsync(tempPath, encryptedBytes, innerCt).ConfigureAwait(false);
                TryApplyCurrentUserAcl(tempPath);
            },
            ct: ct).ConfigureAwait(false);
        TryApplyCurrentUserAcl(FilePath);

        lock (_cacheLock)
        {
            _metadataCache = null;
        }
    }

    private static byte[] ProtectAccounts(List<RobloxAccount> accounts)
    {
        string json = JsonSerializer.Serialize(accounts, JsonOptions);
        byte[] plainBytes = Encoding.UTF8.GetBytes(json);
        try
        {
            return ProtectedData.Protect(plainBytes, AppEntropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    private static RobloxAccount CloneMetadata(RobloxAccount source) => new()
    {
        Id = source.Id,
        Username = source.Username,
        DisplayName = source.DisplayName,
        UserId = source.UserId,
        Cookie = string.Empty,
        Notes = source.Notes,
        CreatedAt = source.CreatedAt,
        LastLaunchedAt = source.LastLaunchedAt,
        IsPrimary = source.IsPrimary,
        RobloxSettings = source.RobloxSettings?.Clone()
    };

    private static void TryApplyCurrentUserAcl(string path)
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var userSid = identity.User;
            if (userSid == null) return;

            var info = new FileInfo(path);
            if (!info.Exists) return;

            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                userSid,
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        catch
        {
            // Best-effort: some virtual/non-NTFS drives may not support FileSecurity
        }
    }

    private static string? BackupCorruptedFile(string filePath)
    {
        string uniqueSuffix = $"{DateTime.UtcNow:yyyyMMddHHmmssfff}_{Guid.NewGuid().ToString("N")[..8]}";
        string backupPath = $"{filePath}.corrupted.{uniqueSuffix}.bak";
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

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
