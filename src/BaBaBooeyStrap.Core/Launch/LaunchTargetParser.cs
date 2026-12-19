using System.Collections.Specialized;
using System.Text.RegularExpressions;
using System.Web;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using BaBaBooeyStrap.Core.Roblox;

namespace BaBaBooeyStrap.Core.Launch;

internal static partial class LaunchTargetParser
{
    [GeneratedRegex(@"/games/(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex GamesPathRegex();

    [GeneratedRegex(@"/users/(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex UsersPathRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_]{3,20}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex UsernameRegex();

    internal static bool IsSafeProtocolUri(string value) =>
        value.Length <= PlaceLauncherUriBuilder.MaxLaunchUriLength &&
        !value.Any(ch => char.IsWhiteSpace(ch) || char.IsControl(ch) || ch == '"');

    internal static bool IsTrustedWebLink(string value) =>
        IsSafeProtocolUri(value) && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        IsTrustedRobloxWebUri(uri);

    public static string NormalizeLaunchArgs(string? rawArgs)
    {
        if (string.IsNullOrWhiteSpace(rawArgs)) return string.Empty;
        if (!rawArgs.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) &&
            !IsTrustedWebLink(rawArgs))
        {
            return rawArgs;
        }

        var target = ParseTargetFromUri(rawArgs);
        if (target.ShareCode is { } code)
            return $"roblox://navigation/share_links?code={Uri.EscapeDataString(code)}&type=Server";

        var fields = new List<string>();
        if (target.PlaceId is > 0) fields.Add($"placeId={target.PlaceId}");
        if (target.UserId is > 0) fields.Add($"userId={target.UserId}");
        if (target.JobId is { } job) fields.Add($"gameInstanceId={Uri.EscapeDataString(job)}");
        if (target.LinkCode is { } link) fields.Add($"linkCode={Uri.EscapeDataString(link)}");
        if (target.AccessCode is { } access) fields.Add($"accessCode={Uri.EscapeDataString(access)}");
        if (target.LaunchData is { } data) fields.Add($"launchData={Uri.EscapeDataString(data)}");

        // Preserve other native navigation links for the client.
        return fields.Count == 0 ? rawArgs : "roblox://experiences/start?" + string.Join('&', fields);
    }

    public static LaunchTarget ParseTargetFromUri(string launchUri)
    {
        if (string.IsNullOrWhiteSpace(launchUri) || !IsSafeProtocolUri(launchUri))
        {
            return new LaunchTarget(LaunchTargetKind.Standard, null);
        }

        try
        {
            if (IsTrustedWebLink(launchUri))
                return ParseTargetInput(launchUri, followUserMode: false);

            if (launchUri.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase))
            {
                // Legacy roblox://placeId=... has no authority or question mark.
                string body = launchUri["roblox://".Length..].Split('#', 2)[0];
                int separator = body.IndexOf('?');
                string path = (separator < 0 ? string.Empty : body[..separator]).TrimEnd('/');
                string queryText = separator < 0 ? body.TrimEnd('/') : body[(separator + 1)..];
                var query = HttpUtility.ParseQueryString(queryText);
                long.TryParse(query["placeId"], out long placeId);
                return ParseQueryTarget(query, placeId,
                    path.Equals("navigation/share_links", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (ArgumentException)
        {
            return new LaunchTarget(LaunchTargetKind.Standard, null);
        }

        if (launchUri.StartsWith("roblox-player:1+", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var parsed = PlaceLauncherUriBuilder.Parse(launchUri);
                if (parsed.UserId is > 0)
                {
                    return new LaunchTarget(
                        LaunchTargetKind.FollowUser,
                        parsed.PlaceId > 0 ? parsed.PlaceId : null,
                        parsed.JobId,
                        parsed.LinkCode,
                        UserId: parsed.UserId,
                        AccessCode: parsed.AccessCode, LaunchData: parsed.LaunchData);
                }

                var kind = !string.IsNullOrWhiteSpace(parsed.LinkCode) || !string.IsNullOrWhiteSpace(parsed.AccessCode)
                    ? LaunchTargetKind.PrivateServer
                    : LaunchTargetKind.Standard;
                return new LaunchTarget(
                    kind,
                    parsed.PlaceId > 0 ? parsed.PlaceId : null,
                    parsed.JobId,
                    parsed.LinkCode,
                    AccessCode: parsed.AccessCode, LaunchData: parsed.LaunchData);
            }
            catch
            {
                return new LaunchTarget(LaunchTargetKind.Standard, null);
            }
        }

        return new LaunchTarget(LaunchTargetKind.Standard, null);
    }

    public static LaunchTarget ParseTargetInput(string input, bool followUserMode)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Target input cannot be empty.", nameof(input));
        }

        var trimmed = input.Trim();

        if (trimmed.StartsWith("user:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("follow:", StringComparison.OrdinalIgnoreCase))
        {
            int colonIdx = trimmed.IndexOf(':');
            string rest = trimmed[(colonIdx + 1)..].Trim();
            if (long.TryParse(rest, out var prefixedUid) && prefixedUid > 0)
            {
                return new LaunchTarget(LaunchTargetKind.FollowUser, null, UserId: prefixedUid);
            }

            string cleanUsername = rest.TrimStart('@').Trim();
            if (UsernameRegex().IsMatch(cleanUsername))
            {
                return new LaunchTarget(LaunchTargetKind.FollowUser, null, Username: cleanUsername);
            }

            throw new ArgumentException($"Invalid Roblox user target: '{input}'.", nameof(input));
        }

        if (trimmed.StartsWith('@'))
        {
            string uname = trimmed[1..].Trim();
            if (UsernameRegex().IsMatch(uname))
            {
                return new LaunchTarget(LaunchTargetKind.FollowUser, null, Username: uname);
            }

            throw new ArgumentException($"Invalid Roblox username: '{input}'.", nameof(input));
        }

        if (followUserMode)
        {
            if (long.TryParse(trimmed, out var rawUserId) && rawUserId > 0)
            {
                return new LaunchTarget(LaunchTargetKind.FollowUser, null, UserId: rawUserId);
            }

            if (!trimmed.Contains('/') && !trimmed.Contains(':') && UsernameRegex().IsMatch(trimmed))
            {
                return new LaunchTarget(LaunchTargetKind.FollowUser, null, Username: trimmed);
            }
        }
        else if (long.TryParse(trimmed, out var rawPlaceId) && rawPlaceId > 0)
        {
            return new LaunchTarget(LaunchTargetKind.Standard, rawPlaceId);
        }

        if (trimmed.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("roblox-player:1+", StringComparison.OrdinalIgnoreCase))
        {
            if (!IsSafeProtocolUri(trimmed))
            {
                throw new ArgumentException($"Invalid or unsafe Roblox protocol URL: '{input}'.", nameof(input));
            }

            var parsedProto = ParseTargetFromUri(trimmed);
            if (parsedProto.PlaceId is > 0 ||
                parsedProto.UserId is > 0 ||
                !string.IsNullOrWhiteSpace(parsedProto.ShareCode) ||
                !string.IsNullOrWhiteSpace(parsedProto.JobId))
            {
                return parsedProto;
            }

            throw new ArgumentException($"Invalid or incomplete Roblox protocol URL: '{input}'.", nameof(input));
        }

        var normalizedInput = trimmed.StartsWith("/", StringComparison.Ordinal)
            ? $"https://www.roblox.com{trimmed}"
            : trimmed;

        if (!Uri.TryCreate(normalizedInput, UriKind.Absolute, out var uri) || !IsTrustedRobloxWebUri(uri))
        {
            throw new ArgumentException($"Invalid or untrusted Roblox target URL: '{input}'.", nameof(input));
        }

        var userMatch = UsersPathRegex().Match(uri.AbsolutePath);
        if (userMatch.Success && long.TryParse(userMatch.Groups[1].Value, out var profileUserId) && profileUserId > 0)
        {
            return new LaunchTarget(LaunchTargetKind.FollowUser, null, UserId: profileUserId);
        }

        var query = HttpUtility.ParseQueryString(uri.Query);
        long? extractedPlaceId = ExtractPlaceId(uri, query);
        bool isSharePath = uri.AbsolutePath.Contains("/share", StringComparison.OrdinalIgnoreCase);

        if (uri.Host.Equals("ro.blox.com", StringComparison.OrdinalIgnoreCase) &&
            extractedPlaceId == null &&
            !isSharePath)
        {
            foreach (var key in new[] { "af_dp", "af_web_dp" })
            {
                string? unwrapped = query[key];
                if (!string.IsNullOrWhiteSpace(unwrapped) &&
                    IsSafeProtocolUri(unwrapped) &&
                    (unwrapped.StartsWith("roblox://", StringComparison.OrdinalIgnoreCase) || IsTrustedWebLink(unwrapped)))
                {
                    var unwrappedTarget = ParseTargetFromUri(unwrapped);
                    if (unwrappedTarget.PlaceId is > 0 ||
                        unwrappedTarget.UserId is > 0 ||
                        !string.IsNullOrWhiteSpace(unwrappedTarget.ShareCode) ||
                        !string.IsNullOrWhiteSpace(unwrappedTarget.JobId))
                    {
                        return unwrappedTarget;
                    }
                }
            }
        }

        return ParseQueryTarget(query, extractedPlaceId, isSharePath);
    }

    private static LaunchTarget ParseQueryTarget(NameValueCollection query, long? placeId, bool isShare)
    {
        if (isShare)
        {
            var shareCode = query["code"];
            if (string.IsNullOrWhiteSpace(shareCode))
            {
                throw new ArgumentException("Share link URL is missing the 'code' query parameter.", nameof(query));
            }

            var shareType = query["type"];
            if (!string.IsNullOrWhiteSpace(shareType) &&
                !string.Equals(shareType, "Server", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Unsupported share link type '{shareType}'. Expected 'Server'.", nameof(query));
            }

            return new LaunchTarget(LaunchTargetKind.ShareLink, PlaceId: null, ShareCode: shareCode.Trim());
        }

        static string? Value(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

        var linkCode = Value(query["privateServerLinkCode"]) ?? Value(query["linkCode"]);
        var accessCode = Value(query["accessCode"]);
        var jobId = Value(query["gameInstanceId"] ?? query["jobId"] ?? query["gameId"]);
        long.TryParse(query["userId"], out long userId);
        if (placeId is not > 0 && userId <= 0 && jobId == null)
            throw new ArgumentException("Missing Roblox launch target.", nameof(query));

        var kind = userId > 0 ? LaunchTargetKind.FollowUser
            : linkCode != null || accessCode != null ? LaunchTargetKind.PrivateServer
            : LaunchTargetKind.Standard;
        return new LaunchTarget(kind, placeId > 0 ? placeId : null, jobId, linkCode,
            UserId: userId > 0 ? userId : null, AccessCode: accessCode, LaunchData: Value(query["launchData"]));
    }

    public static string BuildEffectiveTargetInput(string rawTarget, string? optionalJobId, bool followUserMode)
    {
        if (followUserMode)
        {
            string trimmed = rawTarget?.Trim() ?? string.Empty;
            string effectiveRaw;
            if (long.TryParse(trimmed, out var uid) && uid > 0)
            {
                effectiveRaw = $"user:{uid}";
            }
            else if (!trimmed.StartsWith("user:", StringComparison.OrdinalIgnoreCase) &&
                     !trimmed.StartsWith("follow:", StringComparison.OrdinalIgnoreCase) &&
                     !trimmed.StartsWith('@') &&
                     !trimmed.Contains('/') &&
                     !trimmed.Contains(':') &&
                     UsernameRegex().IsMatch(trimmed))
            {
                effectiveRaw = $"@{trimmed}";
            }
            else
            {
                effectiveRaw = trimmed;
            }

            _ = ParseTargetInput(effectiveRaw, followUserMode: true);
            return effectiveRaw;
        }

        var parsed = ParseTargetInput(rawTarget, followUserMode: false);
        var trimmedJobId = optionalJobId?.Trim();

        if (!string.IsNullOrWhiteSpace(trimmedJobId) &&
            parsed.Kind == LaunchTargetKind.Standard &&
            parsed.PlaceId is > 0 &&
            string.IsNullOrWhiteSpace(parsed.JobId))
        {
            return $"https://www.roblox.com/games/{parsed.PlaceId.Value}?gameInstanceId={Uri.EscapeDataString(trimmedJobId)}";
        }

        return rawTarget.Trim();
    }

    private static bool IsTrustedRobloxWebUri(Uri uri)
    {
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (uri.UserInfo.Length != 0 || uri.OriginalString.Contains('\\')) return false;
        string host = uri.Host;
        return host.Equals("roblox.com", StringComparison.OrdinalIgnoreCase) ||
               host.EndsWith(".roblox.com", StringComparison.OrdinalIgnoreCase) ||
               host.Equals("ro.blox.com", StringComparison.OrdinalIgnoreCase);
    }

    private static long? ExtractPlaceId(Uri uri, NameValueCollection query)
    {
        var match = GamesPathRegex().Match(uri.AbsolutePath);
        if (match.Success && long.TryParse(match.Groups[1].Value, out var pathPlaceId))
        {
            return pathPlaceId;
        }

        var queryPlaceId = query["placeId"];
        if (!string.IsNullOrWhiteSpace(queryPlaceId) && long.TryParse(queryPlaceId, out var parsedQueryPlaceId))
        {
            return parsedQueryPlaceId;
        }

        return null;
    }
}
