using System.Collections.ObjectModel;
using System.IO;
using BaBaBooeyStrap.App.Services;
using BaBaBooeyStrap.Bootstrapper.FastFlags;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Core.FastFlags;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Mods;
using BaBaBooeyStrap.Core.Profiles;

namespace BaBaBooeyStrap.App.ViewModels;

public sealed class StudioViewModel : ViewModelBase
{
    private readonly Settings _settings;
    private readonly IPaths _paths;
    private readonly IFastFlagManager _fastFlagManager;
    private readonly IFastFlagInspectorService _fastFlagInspector;
    private readonly IModPackService _modPackService;
    private readonly IExperienceProfileService _experienceProfileService;
    private readonly Action<string, object?[]> _setLocalizedStatus;

    private ExperienceProfile? _selectedExperienceProfile;
    private FastFlagSnapshot? _selectedSnapshot;
    private IReadOnlyList<ModPackInfo> _discoveredModPacks = Array.Empty<ModPackInfo>();
    private string _modConflictsSummary = string.Empty;
    private string _statusMessage = string.Empty;
    private bool _isBusy;

    public StudioViewModel(
        Settings settings,
        IPaths paths,
        IFastFlagManager fastFlagManager,
        IFastFlagInspectorService fastFlagInspector,
        IModPackService modPackService,
        IExperienceProfileService experienceProfileService,
        Action<string, object?[]>? setLocalizedStatus = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _fastFlagManager = fastFlagManager ?? throw new ArgumentNullException(nameof(fastFlagManager));
        _fastFlagInspector = fastFlagInspector ?? throw new ArgumentNullException(nameof(fastFlagInspector));
        _modPackService = modPackService ?? throw new ArgumentNullException(nameof(modPackService));
        _experienceProfileService = experienceProfileService ?? throw new ArgumentNullException(nameof(experienceProfileService));
        _setLocalizedStatus = setLocalizedStatus ?? ((_, _) => { });
    }

    public ObservableCollection<ExperienceProfile> ExperienceProfiles { get; } = new();
    public ObservableCollection<ModPackConfig> ModPacks { get; } = new();
    public ObservableCollection<ModConflict> ModConflicts { get; } = new();
    public ObservableCollection<FastFlagSnapshot> Snapshots { get; } = new();

    public IReadOnlyList<SoundPackMetadata> AvailableSoundPacks => SoundPackResources.GetAvailablePresets();
    public IReadOnlyList<FastFlagPresetEntry> PresetCatalog => FastFlagPresetCatalog.All;

    public IReadOnlyList<ModPackInfo> DiscoveredModPacks
    {
        get => _discoveredModPacks;
        private set => SetProperty(ref _discoveredModPacks, value);
    }

    public ExperienceProfile? SelectedExperienceProfile
    {
        get => _selectedExperienceProfile;
        set => SetProperty(ref _selectedExperienceProfile, value);
    }

    public string? ActiveDefaultProfileId
    {
        get => _settings.ActiveDefaultProfileId;
        set => SetModelProperty(_settings.ActiveDefaultProfileId, value, v => _settings.ActiveDefaultProfileId = v);
    }

    public SoundPackPreset SelectedSoundPack
    {
        get => _settings.SelectedSoundPack;
        set => SetModelProperty(_settings.SelectedSoundPack, value, v => _settings.SelectedSoundPack = v);
    }

    public FastFlagSnapshot? SelectedSnapshot
    {
        get => _selectedSnapshot;
        set => SetProperty(ref _selectedSnapshot, value);
    }

    public string ModConflictsSummary
    {
        get => _modConflictsSummary;
        private set => SetProperty(ref _modConflictsSummary, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IsBusy = true;
        try
        {
            SyncExperienceProfilesFromSettings();
            await RefreshModPacksAsync(ct).ConfigureAwait(true);
            await RefreshSnapshotsAsync(ct).ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RefreshFromSettings()
    {
        SyncExperienceProfilesFromSettings();
        SyncModPacksFromSettings();
        OnPropertyChanged(nameof(ActiveDefaultProfileId));
        OnPropertyChanged(nameof(SelectedSoundPack));
    }

    public void RefreshLocalizedProperties()
    {
        UpdateModConflictsSummary();
    }

    public ExperienceProfile? ResolveProfileForPlace(long placeId, long? universeId = null) =>
        _experienceProfileService.ResolveForPlace(placeId, universeId);

    public bool SaveExperienceProfile(ExperienceProfile profile, out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(profile);
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(profile.Name))
        {
            errorMessage = LocalizationService.Instance["Str_V2_ProfileInvalid"];
            StatusMessage = errorMessage;
            return false;
        }

        if (profile.PlaceId is <= 0 && profile.UniverseId is <= 0)
        {
            errorMessage = LocalizationService.Instance["Str_V2_ProfileInvalid"];
            StatusMessage = errorMessage;
            return false;
        }

        if (profile.PlaceId is > 0 &&
            _settings.ExperienceProfiles.Any(p => !string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase) && p.PlaceId == profile.PlaceId))
        {
            errorMessage = LocalizationService.Instance["Str_V2_DuplicatePlace"];
            StatusMessage = errorMessage;
            return false;
        }

        profile.Name = profile.Name.Trim();
        profile.NormalizeFastFlagOverrides();

        int existingIdx = _settings.ExperienceProfiles.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0)
        {
            _settings.ExperienceProfiles[existingIdx] = profile;
        }
        else
        {
            _settings.ExperienceProfiles.Add(profile);
        }

        SyncExperienceProfilesFromSettings();
        SelectedExperienceProfile = ExperienceProfiles.FirstOrDefault(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(ExperienceProfiles));
        StatusMessage = string.Empty;
        return true;
    }

    public bool DeleteExperienceProfile(ExperienceProfile? profile)
    {
        if (profile == null) return false;

        int removed = _settings.ExperienceProfiles.RemoveAll(p =>
            ReferenceEquals(p, profile) || string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;

        if (string.Equals(_settings.ActiveDefaultProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            ActiveDefaultProfileId = null;
        }

        if (SelectedExperienceProfile != null && string.Equals(SelectedExperienceProfile.Id, profile.Id, StringComparison.OrdinalIgnoreCase))
        {
            SelectedExperienceProfile = null;
        }

        SyncExperienceProfilesFromSettings();
        OnPropertyChanged(nameof(ExperienceProfiles));
        return true;
    }

    public void SetDefaultExperienceProfile(string? profileId)
    {
        ActiveDefaultProfileId = string.IsNullOrWhiteSpace(profileId) ? null : profileId.Trim();
    }

    public async Task RefreshModPacksAsync(CancellationToken ct = default)
    {
        var installed = await _modPackService.DiscoverPacksAsync(ct).ConfigureAwait(true);
        DiscoveredModPacks = installed;

        var ordered = _settings.ModPacks
            .OrderBy(p => p.Priority)
            .Select(p => p.Clone())
            .ToList();

        foreach (var pack in installed)
        {
            if (!ordered.Any(p => string.Equals(p.Id, pack.Id, StringComparison.OrdinalIgnoreCase)))
            {
                ordered.Add(new ModPackConfig
                {
                    Id = pack.Id,
                    Name = pack.Name,
                    Priority = ordered.Count,
                    Enabled = false
                });
            }
        }

        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].Priority = i;
        }

        _settings.ModPacks = ordered;
        SyncModPacksFromSettings();
        await RefreshModConflictsAsync(ct).ConfigureAwait(true);
    }

    public async Task<IReadOnlyList<ModConflict>> RefreshModConflictsAsync(CancellationToken ct = default)
    {
        var installed = DiscoveredModPacks;
        if (installed.Count == 0 && ModPacks.Any(p => p.Enabled))
        {
            installed = await _modPackService.DiscoverPacksAsync(ct).ConfigureAwait(true);
            DiscoveredModPacks = installed;
        }

        var installedIds = new HashSet<string>(
            installed.Select(p => p.Id),
            StringComparer.OrdinalIgnoreCase);

        var enabled = ModPacks
            .Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.Id) && installedIds.Contains(p.Id))
            .OrderBy(p => p.Priority)
            .ToArray();

        IReadOnlyList<ModConflict> conflicts;
        try
        {
            conflicts = await _modPackService.DetectConflictsAsync(enabled, ct).ConfigureAwait(true);
        }
        catch (DirectoryNotFoundException ex)
        {
            conflicts = Array.Empty<ModConflict>();
            StatusMessage = ex.Message;
        }

        ModConflicts.Clear();
        foreach (var conflict in conflicts)
        {
            ModConflicts.Add(conflict);
        }

        UpdateModConflictsSummary();
        return conflicts;
    }

    public async Task<bool> MoveModPackAsync(int index, int delta, CancellationToken ct = default)
    {
        int targetIndex = index + delta;
        if (index < 0 || index >= ModPacks.Count || targetIndex < 0 || targetIndex >= ModPacks.Count || delta == 0)
        {
            return false;
        }

        ModPacks.Move(index, targetIndex);
        PersistModPackOrder();
        await RefreshModConflictsAsync(ct).ConfigureAwait(true);
        return true;
    }

    public async Task SetModPackEnabledAsync(ModPackConfig config, bool enabled, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Enabled = enabled;
        PersistModPackOrder();
        await RefreshModConflictsAsync(ct).ConfigureAwait(true);
    }

    public Task ApplyOrderedModPacksAsync(IEnumerable<int>? activeRobloxPids = null, CancellationToken ct = default) =>
        _modPackService.ApplyOrderedPacksAsync(
            ModPacks.Where(p => p.Enabled).OrderBy(p => p.Priority),
            activeRobloxPids ?? Array.Empty<int>(),
            ct);

    public Stream? OpenSelectedSoundPreview() => OpenSoundPreview(SelectedSoundPack);

    public Stream? OpenSoundPreview(SoundPackPreset preset) =>
        SoundPackResources.TryOpenPreview(preset, out var stream) ? stream : null;

    public IReadOnlyList<FastFlagPresetEntry> GetPresetsByCategory(FastFlagPresetCategory category) =>
        FastFlagPresetCatalog.GetByCategory(category);

    public FastFlagInspectionResult InspectFlag(string key, object? value) =>
        _fastFlagInspector.InspectFlag(key, value);

    public IReadOnlyList<FastFlagDiffEntry> ComputeDiff(
        IReadOnlyDictionary<string, object?> current,
        IReadOnlyDictionary<string, object?> proposed) =>
        _fastFlagInspector.ComputeDiff(current, proposed);

    public void ApplyCatalogPreset(FastFlagPresetEntry entry, object? value = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (!string.IsNullOrWhiteSpace(entry.MutualExclusionGroup))
        {
            foreach (var peer in FastFlagPresetCatalog.All.Where(p =>
                         string.Equals(p.MutualExclusionGroup, entry.MutualExclusionGroup, StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(p.FlagName, entry.FlagName, StringComparison.OrdinalIgnoreCase)))
            {
                _fastFlagManager.RemoveFlag(peer.FlagName);
            }
        }

        _fastFlagManager.SetFlag(entry.FlagName, value ?? entry.DefaultValue);
        OnPropertyChanged(nameof(PresetCatalog));
    }

    public void SaveFastFlags() => _fastFlagManager.Save();

    public async Task RefreshSnapshotsAsync(CancellationToken ct = default)
    {
        var list = await _fastFlagInspector.ListSnapshotsAsync(ct).ConfigureAwait(true);
        Snapshots.Clear();
        foreach (var snapshot in list)
        {
            Snapshots.Add(snapshot);
        }
    }

    public async Task<FastFlagSnapshot> CreateSnapshotAsync(string label, CancellationToken ct = default)
    {
        string resolvedLabel = string.IsNullOrWhiteSpace(label) ? DateTime.Now.ToString("g") : label.Trim();
        var snapshot = await _fastFlagInspector.CreateSnapshotAsync(resolvedLabel, ct).ConfigureAwait(true);
        await RefreshSnapshotsAsync(ct).ConfigureAwait(true);
        SelectedSnapshot = Snapshots.FirstOrDefault(s => string.Equals(s.SnapshotId, snapshot.SnapshotId, StringComparison.OrdinalIgnoreCase));
        return snapshot;
    }

    public async Task RestoreSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        await _fastFlagInspector.RestoreSnapshotAsync(snapshotId, ct).ConfigureAwait(true);
        _setLocalizedStatus("Str_V2_ConfirmRestore", Array.Empty<object?>());
    }

    public async Task<bool> DeleteSnapshotAsync(string snapshotId, CancellationToken ct = default)
    {
        if (_fastFlagInspector is FastFlagInspectorService concrete)
        {
            bool deleted = await concrete.DeleteSnapshotAsync(snapshotId, ct).ConfigureAwait(true);
            if (deleted)
            {
                await RefreshSnapshotsAsync(ct).ConfigureAwait(true);
            }
            return deleted;
        }

        return false;
    }

    private void PersistModPackOrder()
    {
        for (int i = 0; i < ModPacks.Count; i++)
        {
            ModPacks[i].Priority = i;
        }
        _settings.ModPacks = ModPacks.Select(p => p.Clone()).ToList();
        OnPropertyChanged(nameof(ModPacks));
    }

    private void SyncExperienceProfilesFromSettings()
    {
        ExperienceProfiles.Clear();
        foreach (var profile in _settings.ExperienceProfiles)
        {
            ExperienceProfiles.Add(profile);
        }
    }

    private void SyncModPacksFromSettings()
    {
        ModPacks.Clear();
        foreach (var pack in _settings.ModPacks.OrderBy(p => p.Priority))
        {
            ModPacks.Add(pack.Clone());
        }
    }

    private void UpdateModConflictsSummary()
    {
        ModConflictsSummary = string.Join(
            Environment.NewLine,
            ModConflicts
                .Where(c => !c.IsIdenticalHash)
                .Select(c => LocalizationService.Instance.Format("Str_V2_PackConflict", c.RelativePath, c.WinningPackName)));
    }
}
