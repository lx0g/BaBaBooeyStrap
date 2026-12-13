using BaBaBooeyStrap.Bootstrapper.Deployment.Models;

namespace BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;

public interface IDeploymentManifestParser
{
    IReadOnlyList<PackageRecord> Parse(string manifestContent);

    Task<IReadOnlyList<PackageRecord>> FetchAndParseAsync(
        string cdnBaseUrl,
        string versionGuid,
        HttpClient client,
        string channel = "production",
        string cdnExtension = "",
        CancellationToken ct = default);

    async Task<IReadOnlyList<PackageRecord>> FetchAndParseWithFallbackAsync(
        IReadOnlyList<string> cdnBaseUrls,
        string versionGuid,
        HttpClient client,
        string channel = "production",
        string cdnExtension = "",
        CancellationToken ct = default)
    {
        if (cdnBaseUrls == null || cdnBaseUrls.Count == 0)
        {
            throw new ArgumentException("At least one CDN base URL is required.", nameof(cdnBaseUrls));
        }

        Exception? lastError = null;
        foreach (string cdnUrl in cdnBaseUrls.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await FetchAndParseAsync(cdnUrl, versionGuid, client, channel, cdnExtension, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
            }
        }

        throw lastError ?? new InvalidOperationException("Failed to fetch deployment manifest from all CDN mirrors.");
    }
}
