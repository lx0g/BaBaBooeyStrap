using System.Net;
using System.Net.Http;

namespace BaBaBooeyStrap.Core.Networking;

public sealed class AppHttpClientFactory : IAppHttpClientFactory, IDisposable
{
    public static AppHttpClientFactory Shared { get; } = new(isSharedSingleton: true);

    private readonly SocketsHttpHandler _standardHandler;
    private readonly SocketsHttpHandler _robloxApiHandler;
    private readonly bool _isSharedSingleton;
    private bool _disposed;

    public AppHttpClientFactory()
        : this(isSharedSingleton: false)
    {
    }

    private AppHttpClientFactory(bool isSharedSingleton)
    {
        _isSharedSingleton = isSharedSingleton;
        _standardHandler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All
        };

        _robloxApiHandler = new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            AutomaticDecompression = DecompressionMethods.All
        };
    }

    internal SocketsHttpHandler StandardHandler => _standardHandler;
    internal SocketsHttpHandler RobloxApiHandler => _robloxApiHandler;

    public HttpClient CreateClient(string name = AppHttpClientNames.Default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        string profile = string.IsNullOrWhiteSpace(name) ? AppHttpClientNames.Default : name.Trim();

        if (string.Equals(profile, AppHttpClientNames.RobloxApi, StringComparison.OrdinalIgnoreCase))
        {
            return new HttpClient(_robloxApiHandler, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(15)
            };
        }

        TimeSpan timeout = profile switch
        {
            var p when string.Equals(p, AppHttpClientNames.Download, StringComparison.OrdinalIgnoreCase) => TimeSpan.FromMinutes(10),
            var p when string.Equals(p, AppHttpClientNames.Probe, StringComparison.OrdinalIgnoreCase) => TimeSpan.FromSeconds(5),
            _ => TimeSpan.FromSeconds(30)
        };

        return new HttpClient(_standardHandler, disposeHandler: false)
        {
            Timeout = timeout
        };
    }

    public void Dispose()
    {
        if (_isSharedSingleton || _disposed)
        {
            return;
        }

        _disposed = true;
        _standardHandler.Dispose();
        _robloxApiHandler.Dispose();
    }
}
