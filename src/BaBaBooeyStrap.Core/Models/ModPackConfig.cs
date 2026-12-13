namespace BaBaBooeyStrap.Core.Models;

public sealed class ModPackConfig
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Priority { get; set; }
    public bool Enabled { get; set; } = true;

    public ModPackConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Priority = Priority,
        Enabled = Enabled
    };
}
