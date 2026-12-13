using BaBaBooeyStrap.Bootstrapper.Deployment.Models;

namespace BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;

public interface IPackageDownloader
{
    Task<IReadOnlyList<string>> DownloadPackagesAsync(
        HttpClient client,
        string cdnBaseUrl,
        string versionGuid,
        IEnumerable<PackageRecord> packages,
        string destinationFolder,
        IProgress<PackageDownloadProgress>? progress = null,
        int maxDegreeOfParallelism = 5,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> DownloadPackagesAsync(
        HttpClient client,
        string cdnBaseUrl,
        string versionGuid,
        IEnumerable<PackageRecord> packages,
        string destinationFolder,
        IProgress<PackageDownloadProgress>? progress,
        int maxDegreeOfParallelism,
        string channel,
        CancellationToken ct = default)
    {
        return DownloadPackagesAsync(client, cdnBaseUrl, versionGuid, packages, destinationFolder, progress, maxDegreeOfParallelism, ct);
    }

    Task<IReadOnlyList<string>> DownloadPackagesWithFallbackAsync(
        HttpClient client,
        IReadOnlyList<string> cdnBaseUrls,
        string versionGuid,
        IEnumerable<PackageRecord> packages,
        string destinationFolder,
        IProgress<PackageDownloadProgress>? progress = null,
        int maxDegreeOfParallelism = 5,
        string channel = "production",
        CancellationToken ct = default)
    {
        string primary = cdnBaseUrls?.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u))
            ?? throw new ArgumentException("At least one CDN base URL is required.", nameof(cdnBaseUrls));

        return DownloadPackagesAsync(
            client,
            primary,
            versionGuid,
            packages,
            destinationFolder,
            progress,
            maxDegreeOfParallelism,
            channel,
            ct);
    }
}
