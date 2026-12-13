namespace BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;

public interface ICdnMirrorSelector
{
    Task<string> SelectFastestMirrorAsync(
        IEnumerable<string> mirrorUrls,
        HttpClient? client = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default);

    Task<string> ResolveOptimalCdnUrlAsync(
        CancellationToken ct = default);

    async Task<IReadOnlyList<string>> ResolveOrderedCdnUrlsAsync(
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        string primary = await ResolveOptimalCdnUrlAsync(ct).ConfigureAwait(false);
        var ordered = new List<string>();
        if (!string.IsNullOrWhiteSpace(primary))
        {
            ordered.Add(primary);
        }

        foreach (string mirror in CdnMirrorSelectorDefaults.GlobalMirrors)
        {
            if (!ordered.Contains(mirror, StringComparer.OrdinalIgnoreCase))
            {
                ordered.Add(mirror);
            }
        }

        return ordered;
    }
}

public static class CdnMirrorSelectorDefaults
{
    public static readonly IReadOnlyList<string> GlobalMirrors = new[]
    {
        "https://setup.rbxcdn.com",
        "https://setup-cf.rbxcdn.com",
        "https://setup-ak.rbxcdn.com",
        "https://setup-aws.rbxcdn.com",
        "https://s3.amazonaws.com/setup.roblox.com"
    };

    public const string VersionStudioHash = "version-012732894899482c";
}
