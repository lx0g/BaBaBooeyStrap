namespace BaBaBooeyStrap.Core.Storage;

public class JsonLoadErrorEventArgs : EventArgs
{
    public string FilePath { get; }
    public Exception Exception { get; }
    public string? BackupPath { get; }

    public JsonLoadErrorEventArgs(string filePath, Exception exception, string? backupPath)
    {
        FilePath = filePath;
        Exception = exception;
        BackupPath = backupPath;
    }
}

public interface IJsonManager<T> where T : class, new()
{
    T Prop { get; set; }
    T OriginalProp { get; }
    string FileLocation { get; }
    bool Loaded { get; }
    void Load(bool alertFailure = true);
    void Save();
    bool HasFileOnDiskChanged();
    event EventHandler<JsonLoadErrorEventArgs>? OnLoadError;

    Task LoadAsync(bool alertFailure = true, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Load(alertFailure);
        return Task.CompletedTask;
    }

    Task SaveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Save();
        return Task.CompletedTask;
    }

    Task<bool> HasFileOnDiskChangedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(HasFileOnDiskChanged());
    }
}
