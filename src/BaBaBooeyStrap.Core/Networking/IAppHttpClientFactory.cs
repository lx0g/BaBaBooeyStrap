using System.Net.Http;

namespace BaBaBooeyStrap.Core.Networking;

public static class AppHttpClientNames
{
    public const string Default = "Default";
    public const string RobloxApi = "RobloxApi";
    public const string Download = "Download";
    public const string Probe = "Probe";
}

public interface IAppHttpClientFactory
{
    HttpClient CreateClient(string name = AppHttpClientNames.Default);
}
