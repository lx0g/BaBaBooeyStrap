namespace BaBaBooeyStrap.Core.Models;

public sealed record ModPackInfo(
    string Id,
    string Name,
    string Version,
    string Author,
    string Description,
    string RootPath,
    IReadOnlyList<string> RelativeFiles,
    IReadOnlyDictionary<string, string> FileHashes,
    long TotalBytes);
