using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public class JsonManager<T> : IJsonManager<T> where T : class, new()
{
    private static readonly JsonSerializerOptions DefaultJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string? _customFileLocation;

    public T OriginalProp { get; private set; } = new();
    public T Prop { get; set; } = new();
    public string? LastFileHash { get; private set; }
    public bool Loaded { get; private set; }

    public virtual string ClassName => typeof(T).Name;
    public virtual string FileLocation => _customFileLocation ?? Path.Combine(Paths.Base, $"{ClassName}.json");

    public event EventHandler<JsonLoadErrorEventArgs>? OnLoadError;

    public JsonManager(string? customFileLocation = null)
    {
        _customFileLocation = customFileLocation;
    }

    public virtual void Load(bool alertFailure = true)
    {
        using var fileLock = CrossProcessFileLock.Acquire(FileLocation);

        if (!File.Exists(FileLocation))
        {
            Prop = new T();
            OriginalProp = Clone(Prop);
            Loaded = true;
            SaveUnlocked();
            return;
        }

        try
        {
            string text = ReadAllTextWithRetry(FileLocation);
            ApplyDeserializedContent(text);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            HandleCorruptedFile(ex, alertFailure);
            Prop = new T();
            OriginalProp = Clone(Prop);
            Loaded = true;
            SaveUnlocked();
        }
    }

    public virtual async Task LoadAsync(bool alertFailure = true, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FileLocation, ct: ct).ConfigureAwait(false);

        if (!File.Exists(FileLocation))
        {
            Prop = new T();
            OriginalProp = Clone(Prop);
            Loaded = true;
            await SaveUnlockedAsync(ct).ConfigureAwait(false);
            return;
        }

        try
        {
            string text = await ReadAllTextWithRetryAsync(FileLocation, ct).ConfigureAwait(false);
            ApplyDeserializedContent(text);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            HandleCorruptedFile(ex, alertFailure);
            Prop = new T();
            OriginalProp = Clone(Prop);
            Loaded = true;
            await SaveUnlockedAsync(ct).ConfigureAwait(false);
        }
    }

    public virtual void Save()
    {
        using var fileLock = CrossProcessFileLock.Acquire(FileLocation);
        SaveUnlocked();
    }

    public virtual async Task SaveAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FileLocation, ct: ct).ConfigureAwait(false);
        await SaveUnlockedAsync(ct).ConfigureAwait(false);
    }

    public bool HasFileOnDiskChanged()
    {
        using var fileLock = CrossProcessFileLock.Acquire(FileLocation);
        if (!File.Exists(FileLocation)) return LastFileHash != null;

        string content = ReadAllTextWithRetry(FileLocation);
        return LastFileHash != ComputeHash(content);
    }

    public async Task<bool> HasFileOnDiskChangedAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        await using var fileLock = await CrossProcessFileLock.AcquireAsync(FileLocation, ct: ct).ConfigureAwait(false);
        if (!File.Exists(FileLocation)) return LastFileHash != null;

        string content = await ReadAllTextWithRetryAsync(FileLocation, ct).ConfigureAwait(false);
        return LastFileHash != ComputeHash(content);
    }

    private void ApplyDeserializedContent(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidDataException("Configuration file is empty.");
        }

        T? val = JsonSerializer.Deserialize<T>(text, DefaultJsonOptions);
        T? orig = JsonSerializer.Deserialize<T>(text, DefaultJsonOptions);

        Prop = val ?? throw new InvalidDataException("Deserialization returned null.");
        OriginalProp = orig ?? new T();

        if (Prop is Settings settingsProp)
        {
            SettingsMigration.MigrateFromJson(text, settingsProp);
        }

        if (OriginalProp is Settings settingsOrig)
        {
            SettingsMigration.MigrateFromJson(text, settingsOrig);
        }

        Loaded = true;
        LastFileHash = ComputeHash(text);
    }

    private void HandleCorruptedFile(Exception ex, bool alertFailure)
    {
        string? backupPath = null;
        try
        {
            backupPath = $"{FileLocation}.corrupted.{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
            File.Copy(FileLocation, backupPath, overwrite: true);
        }
        catch { }

        if (alertFailure)
        {
            OnLoadError?.Invoke(this, new JsonLoadErrorEventArgs(FileLocation, ex, backupPath));
        }
    }

    private void SaveUnlocked()
    {
        string text = JsonSerializer.Serialize(Prop, DefaultJsonOptions);
        CrossProcessFileLock.AtomicWrite(FileLocation, tempPath => File.WriteAllText(tempPath, text, Encoding.UTF8));

        OriginalProp = JsonSerializer.Deserialize<T>(text, DefaultJsonOptions) ?? new T();
        LastFileHash = ComputeHash(text);
    }

    private async Task SaveUnlockedAsync(CancellationToken ct)
    {
        string text = JsonSerializer.Serialize(Prop, DefaultJsonOptions);
        await CrossProcessFileLock.AtomicWriteAsync(
            FileLocation,
            (tempPath, innerCt) => File.WriteAllTextAsync(tempPath, text, Encoding.UTF8, innerCt),
            ct: ct).ConfigureAwait(false);

        OriginalProp = JsonSerializer.Deserialize<T>(text, DefaultJsonOptions) ?? new T();
        LastFileHash = ComputeHash(text);
    }

    private static string ReadAllTextWithRetry(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < 10)
            {
                int delayMs = Math.Min(150, 10 << Math.Min(attempt, 4)) + Random.Shared.Next(0, 15);
                CrossProcessFileLock.WaitSync(delayMs);
            }
        }
    }

    private static async Task<string> ReadAllTextWithRetryAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
            }
            catch (IOException) when (attempt < 10)
            {
                int delayMs = Math.Min(150, 10 << Math.Min(attempt, 4)) + Random.Shared.Next(0, 15);
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
        }
    }

    private static string ComputeHash(string content)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash);
    }

    private static T Clone(T source)
    {
        string json = JsonSerializer.Serialize(source, DefaultJsonOptions);
        return JsonSerializer.Deserialize<T>(json, DefaultJsonOptions) ?? new T();
    }
}
