using System.Collections.Concurrent;
using System.Diagnostics;

namespace BaBaBooeyStrap.Core.Storage;

internal static class CrossProcessFileLock
{
    private static readonly ConcurrentDictionary<string, LockEntry> InProcessLocks = new(StringComparer.OrdinalIgnoreCase);

    public static LockScope Acquire(string filePath, TimeSpan? timeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string fullPath = Path.GetFullPath(filePath);
        LockEntry entry = InProcessLocks.GetOrAdd(fullPath, _ => new LockEntry());
        int currentThreadId = Environment.CurrentManagedThreadId;

        if (Volatile.Read(ref entry.SyncOwnerThreadId) == currentThreadId)
        {
            entry.SyncReentryCount++;
            return new LockScope(entry, lockStream: null, isReentrant: true);
        }

        string lockFilePath = GetLockFilePath(fullPath);
        EnsureParentDirectory(lockFilePath);

        TimeSpan waitTimeout = timeout ?? TimeSpan.FromSeconds(15);
        bool semaphoreTaken = false;
        FileStream? lockStream = null;
        try
        {
            var sw = Stopwatch.StartNew();
            semaphoreTaken = entry.Semaphore.Wait(waitTimeout);
            if (!semaphoreTaken)
            {
                throw new TimeoutException($"Timed out waiting for in-process file lock on '{fullPath}'.");
            }

            int attempt = 0;
            while (true)
            {
                try
                {
                    lockStream = new FileStream(
                        lockFilePath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.None);
                    break;
                }
                catch (IOException) when (sw.Elapsed < waitTimeout)
                {
                    int remainingMs = Math.Max(1, (int)(waitTimeout - sw.Elapsed).TotalMilliseconds);
                    int delayMs = Math.Min(remainingMs, Math.Min(50, 5 + (attempt * 5)) + Random.Shared.Next(0, 10));
                    WaitSync(delayMs);
                    attempt++;
                }
                catch (IOException ex)
                {
                    throw new TimeoutException($"Timed out waiting for cross-process file lock on '{fullPath}'.", ex);
                }
            }

            entry.SyncReentryCount = 1;
            Volatile.Write(ref entry.SyncOwnerThreadId, currentThreadId);
            return new LockScope(entry, lockStream, isReentrant: false);
        }
        catch
        {
            lockStream?.Dispose();
            if (semaphoreTaken)
            {
                Volatile.Write(ref entry.SyncOwnerThreadId, -1);
                entry.SyncReentryCount = 0;
                entry.Semaphore.Release();
            }
            throw;
        }
    }

    public static async Task<LockScope> AcquireAsync(
        string filePath,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ct.ThrowIfCancellationRequested();

        string fullPath = Path.GetFullPath(filePath);
        string lockFilePath = GetLockFilePath(fullPath);
        EnsureParentDirectory(lockFilePath);

        LockEntry entry = InProcessLocks.GetOrAdd(fullPath, _ => new LockEntry());
        TimeSpan waitTimeout = timeout ?? TimeSpan.FromSeconds(15);

        bool semaphoreTaken = false;
        FileStream? lockStream = null;
        try
        {
            var sw = Stopwatch.StartNew();
            semaphoreTaken = await entry.Semaphore.WaitAsync(waitTimeout, ct).ConfigureAwait(false);
            if (!semaphoreTaken)
            {
                throw new TimeoutException($"Timed out waiting for in-process file lock on '{fullPath}'.");
            }

            int attempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    lockStream = new FileStream(
                        lockFilePath,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        FileOptions.Asynchronous);
                    break;
                }
                catch (IOException) when (sw.Elapsed < waitTimeout)
                {
                    int remainingMs = Math.Max(1, (int)(waitTimeout - sw.Elapsed).TotalMilliseconds);
                    int delayMs = Math.Min(remainingMs, Math.Min(50, 5 + (attempt * 5)) + Random.Shared.Next(0, 10));
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    attempt++;
                }
                catch (IOException ex)
                {
                    throw new TimeoutException($"Timed out waiting for cross-process file lock on '{fullPath}'.", ex);
                }
            }

            return new LockScope(entry, lockStream, isReentrant: false);
        }
        catch
        {
            if (lockStream != null)
            {
                await lockStream.DisposeAsync().ConfigureAwait(false);
            }
            if (semaphoreTaken)
            {
                entry.Semaphore.Release();
            }
            throw;
        }
    }

    public static void AtomicWrite(string targetPath, Action<string> writeTempFile, int maxMoveRetries = 10)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(writeTempFile);

        EnsureParentDirectory(targetPath);

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            writeTempFile(tempPath);

            if (File.Exists(tempPath))
            {
                using var flushStream = new FileStream(tempPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                flushStream.Flush(flushToDisk: true);
            }

            int retries = Math.Max(0, maxMoveRetries);
            int attempt = 0;
            while (true)
            {
                try
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                    break;
                }
                catch (UnauthorizedAccessException) when (retries == 0)
                {
                    bool targetIsReadOnly = File.Exists(targetPath) &&
                        (File.GetAttributes(targetPath) & FileAttributes.ReadOnly) != 0;
                    if (targetIsReadOnly)
                    {
                        throw;
                    }

                    File.Copy(tempPath, targetPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && retries > 0)
                {
                    retries--;
                    int delayMs = Math.Min(80, 10 << Math.Min(attempt, 3)) + Random.Shared.Next(0, 10);
                    WaitSync(delayMs);
                    attempt++;
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch { }
        }
    }

    public static async Task AtomicWriteAsync(
        string targetPath,
        Func<string, CancellationToken, Task> writeTempFileAsync,
        int maxMoveRetries = 10,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(writeTempFileAsync);
        ct.ThrowIfCancellationRequested();

        EnsureParentDirectory(targetPath);

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await writeTempFileAsync(tempPath, ct).ConfigureAwait(false);

            if (File.Exists(tempPath))
            {
                await using var flushStream = new FileStream(
                    tempPath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous);
                await flushStream.FlushAsync(ct).ConfigureAwait(false);
                flushStream.Flush(flushToDisk: true);
            }

            int retries = Math.Max(0, maxMoveRetries);
            int attempt = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    File.Move(tempPath, targetPath, overwrite: true);
                    break;
                }
                catch (UnauthorizedAccessException) when (retries == 0)
                {
                    bool targetIsReadOnly = File.Exists(targetPath) &&
                        (File.GetAttributes(targetPath) & FileAttributes.ReadOnly) != 0;
                    if (targetIsReadOnly)
                    {
                        throw;
                    }

                    File.Copy(tempPath, targetPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && retries > 0)
                {
                    retries--;
                    int delayMs = Math.Min(80, 10 << Math.Min(attempt, 3)) + Random.Shared.Next(0, 15);
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                    attempt++;
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch { }
        }
    }

    internal static void WaitSync(int milliseconds)
    {
        if (milliseconds <= 0)
        {
            return;
        }

        using var delayEvent = new ManualResetEventSlim(initialState: false);
        delayEvent.Wait(milliseconds);
    }

    private static string GetLockFilePath(string fullPath) =>
        fullPath.EndsWith(".lock", StringComparison.OrdinalIgnoreCase)
            ? $"{fullPath}.lck"
            : $"{fullPath}.lock";

    private static void EnsureParentDirectory(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }

    internal sealed class LockEntry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int SyncOwnerThreadId = -1;
        public int SyncReentryCount;
    }

    internal sealed class LockScope : IDisposable, IAsyncDisposable
    {
        private readonly LockEntry _entry;
        private readonly FileStream? _lockStream;
        private readonly bool _isReentrant;
        private int _disposed;

        public LockScope(LockEntry entry, FileStream? lockStream, bool isReentrant)
        {
            _entry = entry;
            _lockStream = lockStream;
            _isReentrant = isReentrant;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_isReentrant)
            {
                _entry.SyncReentryCount--;
                return;
            }

            Volatile.Write(ref _entry.SyncOwnerThreadId, -1);
            _entry.SyncReentryCount = 0;

            try
            {
                _lockStream?.Dispose();
            }
            catch { }
            finally
            {
                _entry.Semaphore.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            if (_isReentrant)
            {
                _entry.SyncReentryCount--;
                return;
            }

            Volatile.Write(ref _entry.SyncOwnerThreadId, -1);
            _entry.SyncReentryCount = 0;

            try
            {
                if (_lockStream != null)
                {
                    await _lockStream.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch { }
            finally
            {
                _entry.Semaphore.Release();
            }
        }
    }
}
