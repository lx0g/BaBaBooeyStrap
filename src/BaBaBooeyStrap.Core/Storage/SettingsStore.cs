using BaBaBooeyStrap.Core.Models;

namespace BaBaBooeyStrap.Core.Storage;

public class SettingsStore : JsonManager<Settings>
{
    public int CurrentSchemaVersion => Settings.CurrentSettingsVersion;

    public override string ClassName => nameof(Settings);

    public SettingsStore(string? customFileLocation = null)
        : base(customFileLocation)
    {
    }
}
