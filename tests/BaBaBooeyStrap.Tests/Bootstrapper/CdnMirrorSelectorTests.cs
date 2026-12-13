using System.Diagnostics;
using System.Net;
using System.Text;
using BaBaBooeyStrap.Bootstrapper.Deployment;
using BaBaBooeyStrap.Bootstrapper.Deployment.Abstractions;
using BaBaBooeyStrap.Core.Networking;
using BaBaBooeyStrap.Tests.Mocks;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class CdnMirrorSelectorTests
{
    [Fact]
    public async Task ResolveOptimalCdnUrlAsync_VersionStudio404_FallsBackToVersionEndpoint()
    {
        string targetMirror = CdnMirrorSelectorDefaults.GlobalMirrors[2];
        var handler = new MockHttpMessageHandler
        {
            FallbackHandler = (req, _) =>
            {
                string url = req.RequestUri!.ToString();
                if (url.StartsWith(targetMirror, StringComparison.OrdinalIgnoreCase))
                {
                    if (url.EndsWith("/versionStudio", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
                    }

                    if (url.EndsWith("/version", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("version-abcdef1234567890", Encoding.UTF8, "text/plain")
                        });
                    }
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        };

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        string winner = await selector.ResolveOptimalCdnUrlAsync();
        winner.Should().Be(targetMirror);
    }

    [Fact]
    public async Task ResolveOptimalCdnUrlAsync_VersionStudio200HtmlSoft404_FallsBackToVersion_AndRejectsFullCaptivePortal()
    {
        string captivePortalMirror = CdnMirrorSelectorDefaults.GlobalMirrors[0];
        string soft404HealthyMirror = CdnMirrorSelectorDefaults.GlobalMirrors[1];

        var handler = new MockHttpMessageHandler
        {
            FallbackHandler = (req, _) =>
            {
                string url = req.RequestUri!.ToString();
                if (url.StartsWith(captivePortalMirror, StringComparison.OrdinalIgnoreCase))
                {
                    if (req.Method == HttpMethod.Head)
                    {
                        // Even if HEAD / returns 200 without text/html, /version returning 200 text/html must reject this mirror
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
                    }

                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html><body>Captive Portal Login</body></html>", Encoding.UTF8, "text/html")
                    });
                }

                if (url.StartsWith(soft404HealthyMirror, StringComparison.OrdinalIgnoreCase))
                {
                    if (url.EndsWith("/versionStudio", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("<html><body>Soft 404</body></html>", Encoding.UTF8, "text/html")
                        });
                    }

                    if (url.EndsWith("/version", StringComparison.OrdinalIgnoreCase))
                    {
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent("version-fedcba9876543210", Encoding.UTF8, "text/plain")
                        });
                    }
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        };

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        string winner = await selector.ResolveOptimalCdnUrlAsync(forceRefresh: true);
        winner.Should().Be(soft404HealthyMirror);
    }

    [Fact]
    public async Task ResolveOptimalCdnUrlAsync_WhenBothVersionStudioAndVersionReturnHtml_RejectsMirrorAndFallsBack()
    {
        string captiveMirror = CdnMirrorSelectorDefaults.GlobalMirrors[1];
        var handler = new MockHttpMessageHandler
        {
            FallbackHandler = (req, _) =>
            {
                string url = req.RequestUri!.ToString();
                if (url.StartsWith(captiveMirror, StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html>captive</html>", Encoding.UTF8, "text/html")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }
        };

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        // No healthy mirrors -> returns default GlobalMirrors[0] instead of captiveMirror (GlobalMirrors[1])
        string winner = await selector.ResolveOptimalCdnUrlAsync(forceRefresh: true);
        winner.Should().Be(CdnMirrorSelectorDefaults.GlobalMirrors[0]);
    }

    [Fact]
    public async Task ResolveOrderedCdnUrlsAsync_RanksFastestHealthyMirrorsFirst_AndRetainsFallbacks()
    {
        string fastestMirror = CdnMirrorSelectorDefaults.GlobalMirrors[3];
        string secondMirror = CdnMirrorSelectorDefaults.GlobalMirrors[1];

        var handler = new MockHttpMessageHandler
        {
            FallbackHandler = async (req, ct) =>
            {
                string url = req.RequestUri!.ToString();
                if (url.StartsWith(fastestMirror, StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(CdnMirrorSelectorDefaults.VersionStudioHash)
                    };
                }

                if (url.StartsWith(secondMirror, StringComparison.OrdinalIgnoreCase))
                {
                    await Task.Delay(60, ct);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(CdnMirrorSelectorDefaults.VersionStudioHash)
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
        };

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        var ordered = await selector.ResolveOrderedCdnUrlsAsync();

        ordered.Should().HaveCount(CdnMirrorSelectorDefaults.GlobalMirrors.Count);
        ordered[0].Should().Be(fastestMirror);
        ordered.Should().Contain(secondMirror);
        ordered.Should().Contain(CdnMirrorSelectorDefaults.GlobalMirrors[0]);
    }

    [Fact]
    public async Task SelectFastestMirrorAsync_ProbesInParallel_AndSelectsLowestLatency()
    {
        const string slow = "https://slow.rbxcdn.com/ping";
        const string fast = "https://fast.rbxcdn.com/ping";
        const string failing = "https://down.rbxcdn.com/ping";

        var handler = new MockHttpMessageHandler
        {
            FallbackHandler = async (req, ct) =>
            {
                string url = req.RequestUri!.ToString();
                if (url == slow)
                {
                    await Task.Delay(120, ct);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }

                if (url == fast)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }

                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }
        };

        using var client = handler.ToHttpClient();
        var selector = new CdnMirrorSelector(client);

        var sw = Stopwatch.StartNew();
        string winner = await selector.SelectFastestMirrorAsync([slow, failing, fast], timeout: TimeSpan.FromSeconds(2));
        sw.Stop();

        winner.Should().Be(fast);
        sw.ElapsedMilliseconds.Should().BeLessThan(1500);
    }

    [Fact]
    public void CdnMirrorSelector_AcceptsAppHttpClientFactory()
    {
        using var factory = new AppHttpClientFactory();
        var selector = new CdnMirrorSelector(factory);
        selector.Should().NotBeNull();
    }
}
