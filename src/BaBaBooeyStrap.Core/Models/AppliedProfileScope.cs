namespace BaBaBooeyStrap.Core.Models;

public sealed class AppliedProfileScope : IAsyncDisposable, IDisposable
{
    private readonly Action? _restoreSync;
    private readonly Func<ValueTask>? _restoreAsync;
    private int _disposed;

    public AppliedProfileScope(
        ExperienceProfile profile,
        IReadOnlyDictionary<string, object?>? previousFastFlags = null,
        Action? restoreSync = null,
        Func<ValueTask>? restoreAsync = null)
    {
        Profile = profile ?? throw new ArgumentNullException(nameof(profile));
        PreviousFastFlags = previousFastFlags ?? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        _restoreSync = restoreSync;
        _restoreAsync = restoreAsync;
    }

    public ExperienceProfile Profile { get; }
    public IReadOnlyDictionary<string, object?> PreviousFastFlags { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_restoreSync != null)
        {
            _restoreSync();
        }
        else if (_restoreAsync != null)
        {
            _restoreAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_restoreAsync != null)
        {
            await _restoreAsync().ConfigureAwait(false);
        }
        else
        {
            _restoreSync?.Invoke();
        }
    }
}
