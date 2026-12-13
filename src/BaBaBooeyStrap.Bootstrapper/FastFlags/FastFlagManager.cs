using System.Globalization;
using System.Text;
using System.Text.Json;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Storage;
using BaBaBooeyStrap.Core.Models.Enums;

namespace BaBaBooeyStrap.Bootstrapper.FastFlags;

public sealed class FastFlagManager : IFastFlagManager
{
    private readonly string _filePath;
    private readonly Dictionary<string, object> _flags = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, object> _originalFlags = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    public string FilePath => _filePath;

    public IReadOnlyDictionary<string, object> Flags
    {
        get
        {
            lock (_lock)
            {
                return new Dictionary<string, object>(_flags, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public bool Changed
    {
        get
        {
            lock (_lock)
            {
                if (_flags.Count != _originalFlags.Count) return true;
                foreach (var (k, v) in _flags)
                {
                    if (!_originalFlags.TryGetValue(k, out var origVal)) return true;
                    if (!ValuesEqual(v, origVal)) return true;
                }
                return false;
            }
        }
    }

    public FastFlagManager(string filePath)
    {
        _filePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
    }

    public void SetFlag(string name, object value)
    {
        lock (_lock)
        {
            SetFlagUnlocked(name, value);
        }
    }

    public bool RemoveFlag(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        lock (_lock)
        {
            return RemoveFlagUnlocked(name);
        }
    }

    private void SetFlagUnlocked(string name, object value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Flag name cannot be null or whitespace.", nameof(name));
        }
        ArgumentNullException.ThrowIfNull(value);

        _flags[name.Trim()] = Normalize(name.Trim(), value);
    }

    private bool RemoveFlagUnlocked(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return _flags.Remove(name.Trim());
    }

    public object? GetFlag(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        lock (_lock)
        {
            return _flags.TryGetValue(name.Trim(), out var val) ? val : null;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _flags.Clear();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            using var fileLock = CrossProcessFileLock.Acquire(_filePath);
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = ExportJsonUnlocked();
            CrossProcessFileLock.AtomicWrite(_filePath, tempFile =>
            {
                File.WriteAllText(tempFile, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            });

            _originalFlags = new Dictionary<string, object>(_flags, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void Load()
    {
        lock (_lock)
        {
            using var fileLock = CrossProcessFileLock.Acquire(_filePath);
            if (!File.Exists(_filePath))
            {
                _flags.Clear();
                _originalFlags.Clear();
                return;
            }

            string content = File.ReadAllText(_filePath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(content))
            {
                _flags.Clear();
                _originalFlags.Clear();
                return;
            }

            try
            {
                _flags.Clear();
                ImportJsonUnlocked(content, allowFragmentWrap: false);
                _originalFlags = new Dictionary<string, object>(_flags, StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException)
            {
                // Corrupted JSON recovery: create backup copies and reinitialize cleanly
                string backup = $"{_filePath}.corrupted.{DateTime.UtcNow:yyyyMMdd_HHmmss}.bak";
                string standardBak = $"{_filePath}.bak";
                try { File.Copy(_filePath, backup, true); } catch { }
                try { File.Copy(_filePath, standardBak, true); } catch { }

                _flags.Clear();
                _originalFlags.Clear();

                try
                {
                    CrossProcessFileLock.AtomicWrite(_filePath, tempFile =>
                    {
                        File.WriteAllText(tempFile, "{}", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    });
                }
                catch { }
            }
        }
    }

    public string ExportJson()
    {
        lock (_lock)
        {
            return ExportJsonUnlocked();
        }
    }

    private string ExportJsonUnlocked()
    {
        return JsonSerializer.Serialize(_flags, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    public static object Normalize(string key, object value)
    {
        value = UnwrapJsonElement(value);
        if (value is not string text) return value;
        var type = FastFlag.InferType(key);
        if (type == FastFlagType.Boolean && bool.TryParse(text.Trim(), out bool flag)) return flag;
        if (type == FastFlagType.Integer &&
            long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
            return integer;
        return text;
    }

    private static object UnwrapJsonElement(object value)
    {
        if (value is not JsonElement el) return value;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => el.TryGetInt64(out long l) ? (object)l : el.GetDouble(),
            JsonValueKind.String => el.GetString() ?? string.Empty,
            _ => el.ToString()
        };
    }

    private static bool ValuesEqual(object? a, object? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (a.GetType() == b.GetType()) return Equals(a, b);
        if (TryToInt64(a, out long la) && TryToInt64(b, out long lb))
        {
            return la == lb;
        }
        return false;
    }

    private static bool TryToInt64(object value, out long result)
    {
        switch (value)
        {
            case sbyte v: result = v; return true;
            case byte v: result = v; return true;
            case short v: result = v; return true;
            case ushort v: result = v; return true;
            case int v: result = v; return true;
            case uint v: result = v; return true;
            case long v: result = v; return true;
            case ulong v when v <= long.MaxValue: result = (long)v; return true;
            default: result = 0; return false;
        }
    }

    internal void RestoreFromJson(string json)
    {
        var restored = new FastFlagManager(_filePath);
        restored.ImportJsonUnlocked(json, allowFragmentWrap: false);
        lock (_lock)
        {
            restored.Save();
            _flags.Clear();
            foreach (var pair in restored.Flags) _flags.Add(pair.Key, pair.Value);
            _originalFlags = new(_flags, StringComparer.OrdinalIgnoreCase);
        }
    }

    public void ImportJson(string json)
    {
        lock (_lock)
        {
            ImportJsonUnlocked(json, allowFragmentWrap: true);
        }
    }

    private void ImportJsonUnlocked(string json, bool allowFragmentWrap)
    {
        if (string.IsNullOrWhiteSpace(json)) return;

        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, options);
        }
        catch (JsonException) when (allowFragmentWrap)
        {
            string trimmed = json.Trim();
            string wrapped = trimmed;
            if (!wrapped.StartsWith("{", StringComparison.Ordinal))
            {
                wrapped = "{\n" + wrapped;
            }
            if (!wrapped.EndsWith("}", StringComparison.Ordinal))
            {
                wrapped = wrapped + "\n}";
            }

            if (wrapped != trimmed)
            {
                doc = JsonDocument.Parse(wrapped, options);
            }
            else
            {
                throw;
            }
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                if (!allowFragmentWrap)
                {
                    throw new JsonException("FastFlag root element must be a JSON object.");
                }
                return;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                string key = prop.Name.Trim();
                if (string.IsNullOrWhiteSpace(key))
                {
                    continue;
                }

                switch (prop.Value.ValueKind)
                {
                    case JsonValueKind.True:
                    case JsonValueKind.False:
                        _flags[key] = prop.Value.GetBoolean();
                        break;
                    case JsonValueKind.Number:
                        if (prop.Value.TryGetInt64(out long lVal))
                        {
                            _flags[key] = lVal;
                        }
                        else
                        {
                            _flags[key] = prop.Value.GetDouble();
                        }
                        break;
                    case JsonValueKind.String:
                        string str = prop.Value.GetString()!;
                        _flags[key] = Normalize(key, str);
                        break;
                    case JsonValueKind.Null:
                    case JsonValueKind.Undefined:
                        _flags.Remove(key);
                        break;
                    default:
                        _flags[key] = prop.Value.ToString();
                        break;
                }
            }
        }
    }

    public void ApplyPreset(string presetKey, object value)
    {
        ArgumentNullException.ThrowIfNull(presetKey);
        ArgumentNullException.ThrowIfNull(value);

        lock (_lock)
        {
            object unwrapped = UnwrapJsonElement(value);
            switch (presetKey.ToLowerInvariant())
            {
                case "rendering.msaa":
                case "msaa":
                    SetFlagUnlocked("FIntDebugForceMSAASamples", unwrapped);
                    break;
                case "rendering.mode.vulkan":
                case "rendering.vulkan":
                case "vulkan":
                    if (TryParseBoolValue(unwrapped, out bool vulkanEnabled) && !vulkanEnabled)
                    {
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferVulkan");
                    }
                    else
                    {
                        SetFlagUnlocked("FFlagDebugGraphicsPreferVulkan", true);
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferD3D11");
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferOpenGL");
                    }
                    break;
                case "rendering.mode.d3d11":
                case "rendering.d3d11":
                case "d3d11":
                    if (TryParseBoolValue(unwrapped, out bool d3d11Enabled) && !d3d11Enabled)
                    {
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferD3D11");
                    }
                    else
                    {
                        SetFlagUnlocked("FFlagDebugGraphicsPreferD3D11", true);
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferVulkan");
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferOpenGL");
                    }
                    break;
                case "rendering.mode.opengl":
                case "rendering.opengl":
                case "opengl":
                    if (TryParseBoolValue(unwrapped, out bool openglEnabled) && !openglEnabled)
                    {
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferOpenGL");
                    }
                    else
                    {
                        SetFlagUnlocked("FFlagDebugGraphicsPreferOpenGL", true);
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferD3D11");
                        RemoveFlagUnlocked("FFlagDebugGraphicsPreferVulkan");
                    }
                    break;
                case "rendering.texturequality":
                case "texturequality":
                    if (TryParseBoolValue(unwrapped, out bool texBool))
                    {
                        if (!texBool)
                        {
                            RemoveFlagUnlocked("DFFlagTextureQualityOverrideEnabled");
                            RemoveFlagUnlocked("DFIntTextureQualityOverride");
                        }
                        else
                        {
                            SetFlagUnlocked("DFFlagTextureQualityOverrideEnabled", true);
                            SetFlagUnlocked("DFIntTextureQualityOverride", 3);
                        }
                    }
                    else
                    {
                        int texQuality = Convert.ToInt32(unwrapped, CultureInfo.InvariantCulture);
                        if (texQuality < 0)
                        {
                            RemoveFlagUnlocked("DFFlagTextureQualityOverrideEnabled");
                            RemoveFlagUnlocked("DFIntTextureQualityOverride");
                        }
                        else
                        {
                            SetFlagUnlocked("DFFlagTextureQualityOverrideEnabled", true);
                            SetFlagUnlocked("DFIntTextureQualityOverride", Math.Clamp(texQuality, 0, 3));
                        }
                    }
                    break;
                case "rendering.lighting.voxel":
                case "lighting.voxel":
                case "voxel":
                    if (TryParseBoolValue(unwrapped, out bool voxelEnabled) && !voxelEnabled)
                    {
                        RemoveFlagUnlocked("DFFlagDebugRenderForceTechnologyVoxel");
                    }
                    else
                    {
                        SetFlagUnlocked("DFFlagDebugRenderForceTechnologyVoxel", true);
                        RemoveFlagUnlocked("DFFlagDebugForceFutureIsBrightPhase2");
                        RemoveFlagUnlocked("FFlagDebugForceFutureIsBrightPhase3");
                    }
                    break;
                case "rendering.lighting.shadowmap":
                case "lighting.shadowmap":
                case "shadowmap":
                    if (TryParseBoolValue(unwrapped, out bool shadowEnabled) && !shadowEnabled)
                    {
                        RemoveFlagUnlocked("DFFlagDebugForceFutureIsBrightPhase2");
                    }
                    else
                    {
                        SetFlagUnlocked("DFFlagDebugForceFutureIsBrightPhase2", true);
                        RemoveFlagUnlocked("DFFlagDebugRenderForceTechnologyVoxel");
                        RemoveFlagUnlocked("FFlagDebugForceFutureIsBrightPhase3");
                    }
                    break;
                case "rendering.lighting.future":
                case "lighting.future":
                case "future":
                    if (TryParseBoolValue(unwrapped, out bool futureEnabled) && !futureEnabled)
                    {
                        RemoveFlagUnlocked("FFlagDebugForceFutureIsBrightPhase3");
                    }
                    else
                    {
                        SetFlagUnlocked("FFlagDebugForceFutureIsBrightPhase3", true);
                        RemoveFlagUnlocked("DFFlagDebugRenderForceTechnologyVoxel");
                        RemoveFlagUnlocked("DFFlagDebugForceFutureIsBrightPhase2");
                    }
                    break;
                case "rendering.lighting.disablepostfx":
                case "disablepostfx":
                    SetFlagUnlocked("FFlagDisablePostFx", unwrapped);
                    break;
                case "ui.fontsizepadding":
                case "fontsizepadding":
                    int padding = Math.Clamp(Convert.ToInt32(unwrapped, CultureInfo.InvariantCulture), 0, 32);
                    SetFlagUnlocked("FIntFontSizePadding", padding);
                    break;
                case "system.targetfps":
                case "targetfps":
                    int fps = Math.Clamp(Convert.ToInt32(unwrapped, CultureInfo.InvariantCulture), 0, 1000);
                    SetFlagUnlocked("DFIntTaskSchedulerTargetFps", fps);
                    break;
                case "rendering.frmqualityoverride":
                case "frmqualityoverride":
                    int quality = Math.Clamp(Convert.ToInt32(unwrapped, CultureInfo.InvariantCulture), 1, 21);
                    SetFlagUnlocked("DFIntDebugFRMQualityLevelOverride", quality);
                    break;
                case "geometry.meshlod":
                case "meshlod":
                    int num = Math.Clamp(Convert.ToInt32(unwrapped, CultureInfo.InvariantCulture), 0, 3);
                    SetFlagUnlocked("DFIntCSGLevelOfDetailSwitchingDistanceStatic", num);
                    SetFlagUnlocked("DFIntCSGLevelOfDetailSwitchingDistance", (Math.Clamp(num - 0, 0, 3) + 1) * 250);
                    SetFlagUnlocked("DFIntCSGLevelOfDetailSwitchingDistanceL12", (Math.Clamp(num - 1, 0, 3) + 1) * 250);
                    SetFlagUnlocked("DFIntCSGLevelOfDetailSwitchingDistanceL23", (Math.Clamp(num - 2, 0, 3) + 1) * 250);
                    SetFlagUnlocked("DFIntCSGLevelOfDetailSwitchingDistanceL34", (Math.Clamp(num - 3, 0, 3) + 1) * 250);
                    break;
                case "rendering.disablescaling":
                case "disablescaling":
                    SetFlagUnlocked("DFFlagDisableDPIScale", unwrapped);
                    break;
                case "rendering.manualfullscreen":
                case "manualfullscreen":
                    SetFlagUnlocked("FFlagHandleAltEnterFullscreenManually", unwrapped);
                    break;
                default:
                    string resolvedKey = FastFlagPresetCatalog.PresetFlags.TryGetValue(presetKey, out string? catalogFlag)
                        ? catalogFlag
                        : FastFlagPresets.PresetFlags.GetValueOrDefault(presetKey, presetKey);
                    SetFlagUnlocked(resolvedKey, unwrapped);
                    break;
            }
        }
    }

    public void SetPreset(string prefix, object? value)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        lock (_lock)
        {
            foreach (var item in FastFlagPresetCatalog.PresetFlags.Where(x => MatchesPresetPrefix(x.Key, prefix)))
            {
                if (value == null)
                {
                    RemoveFlagUnlocked(item.Value);
                }
                else
                {
                    SetFlagUnlocked(item.Value, value);
                }
            }
        }
    }

    public void SetPresetEnum(string prefix, string target, object? value)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        ArgumentNullException.ThrowIfNull(target);
        string fullTarget = prefix + "." + target;
        lock (_lock)
        {
            var matching = FastFlagPresetCatalog.PresetFlags
                .Where(x => MatchesPresetPrefix(x.Key, prefix))
                .ToList();

            string? targetGroup = FastFlagPresetCatalog.TryGetEntry(fullTarget, out var targetEntry)
                ? targetEntry?.MutualExclusionGroup
                : null;

            bool hasAnyGroupedMatch = targetEntry is null && matching.Any(x =>
                FastFlagPresetCatalog.TryGetEntry(x.Key, out var entry) &&
                !string.IsNullOrWhiteSpace(entry?.MutualExclusionGroup));

            foreach (var item in matching)
            {
                if (MatchesPresetPrefix(item.Key, fullTarget))
                {
                    if (value == null) RemoveFlagUnlocked(item.Value);
                    else SetFlagUnlocked(item.Value, value);
                }
                else if (targetGroup is not null)
                {
                    if (FastFlagPresetCatalog.TryGetEntry(item.Key, out var siblingEntry) &&
                        string.Equals(siblingEntry?.MutualExclusionGroup, targetGroup, StringComparison.OrdinalIgnoreCase))
                    {
                        RemoveFlagUnlocked(item.Value);
                    }
                }
                else if (targetEntry is null)
                {
                    if (!hasAnyGroupedMatch ||
                        (FastFlagPresetCatalog.TryGetEntry(item.Key, out var siblingEntry) &&
                         !string.IsNullOrWhiteSpace(siblingEntry?.MutualExclusionGroup)))
                    {
                        RemoveFlagUnlocked(item.Value);
                    }
                }
            }
        }
    }

    private static bool MatchesPresetPrefix(string presetKey, string prefix)
    {
        if (string.IsNullOrEmpty(prefix)) return false;
        return presetKey.Equals(prefix, StringComparison.OrdinalIgnoreCase)
            || presetKey.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseBoolValue(object value, out bool result)
    {
        if (value is bool b)
        {
            result = b;
            return true;
        }
        return bool.TryParse(value.ToString(), out result);
    }

    public string? GetPreset(string name)
    {
        if (string.IsNullOrWhiteSpace(name) ||
            !FastFlagPresetCatalog.PresetFlags.TryGetValue(name, out string? flagName))
        {
            return null;
        }
        return GetFlag(flagName)?.ToString();
    }
}
