using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding C2 (end-to-end against the real pipeline): X-Forwarded-* headers from
/// untrusted clients are ignored, trusted proxies still work, a spoofed host is rejected and the
/// issuer is PublicOrigin.
///
/// TestServer has no client address, so a startup filter sets <c>RemoteIpAddress</c> from the
/// test-only <c>X-Test-Remote-Ip</c> header (outermost, before the host's own pipeline) and
/// records the address the host's pipeline ended up with.
/// </summary>
[Collection(HostTestCollection.Name)]
public class ForwardedHeadersPipelineTests
{
    private const string PublicOrigin = "https://id.example.com";
    private const string DiscoveryPath = "/.well-known/openid-configuration";
    private const string UntrustedClient = "203.0.113.5";
    private const string TrustedProxy = "10.1.2.3";

    private readonly HostApplicationFactory _factory;

    public ForwardedHeadersPipelineTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Untrusted_Client_Cannot_Spoof_Ip_Host_Or_Scheme()
    {
        var (factory, observed) = CreateFactory();
        using var _ = factory;
        var client = factory.CreateClient();

        using var request = Request(UntrustedClient);
        request.Headers.Add("X-Forwarded-For", "127.0.0.1");
        request.Headers.Add("X-Forwarded-Host", "evil.tld");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var discovery = await ReadJsonAsync(response);
        Assert.Equal(PublicOrigin, discovery.GetProperty("issuer").GetString());
        Assert.DoesNotContain("evil.tld", discovery.GetRawText());
        // forwarded headers were not applied: request stays http://localhost
        Assert.StartsWith("http://localhost/", discovery.GetProperty("jwks_uri").GetString());
        // the client IP was not replaced by the spoofed X-Forwarded-For
        Assert.Equal(UntrustedClient, observed[request.Headers.GetValues("X-Test-Id").Single()]);
    }

    [Fact]
    public async Task Trusted_Proxy_Forwards_Client_Ip_Host_And_Scheme()
    {
        var (factory, observed) = CreateFactory();
        using var _ = factory;
        var client = factory.CreateClient();

        using var request = Request(TrustedProxy);
        request.Headers.Add("X-Forwarded-For", "198.51.100.7");
        request.Headers.Add("X-Forwarded-Host", "id.example.com");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var discovery = await ReadJsonAsync(response);
        Assert.Equal(PublicOrigin, discovery.GetProperty("issuer").GetString());
        Assert.StartsWith("https://id.example.com/", discovery.GetProperty("jwks_uri").GetString());
        Assert.Equal("198.51.100.7", observed[request.Headers.GetValues("X-Test-Id").Single()]);
    }

    [Theory]
    [InlineData(UntrustedClient, "evil.tld", null)]          // spoofed Host header
    [InlineData(TrustedProxy, "localhost", "evil.tld")]      // proxy forwards a foreign host
    public async Task Foreign_Host_Is_Rejected(string remoteIp, string host, string? forwardedHost)
    {
        var (factory, _) = CreateFactory();
        using var __ = factory;
        var client = factory.CreateClient();

        using var request = Request(remoteIp);
        request.Headers.Host = host;
        if (forwardedHost is not null)
        {
            request.Headers.Add("X-Forwarded-Host", forwardedHost);
        }

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TrustAllProxies_Restores_Legacy_Behaviour()
    {
        var (factory, observed) = CreateFactory(("IdentityServer:ForwardedHeaders:TrustAllProxies", "true"));
        using var _ = factory;
        var client = factory.CreateClient();

        using var request = Request(UntrustedClient);
        request.Headers.Add("X-Forwarded-For", "198.51.100.9");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("198.51.100.9", observed[request.Headers.GetValues("X-Test-Id").Single()]);
    }

    private (WebApplicationFactory<Program> Factory, ConcurrentDictionary<string, string?> Observed) CreateFactory(
        params (string Key, string Value)[] settings)
    {
        var observed = new ConcurrentDictionary<string, string?>();

        var factory = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("IdentityServer:PublicOrigin", PublicOrigin);
            b.UseSetting("IdentityServer:ForwardedHeaders:KnownNetworks", "10.0.0.0/8");
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }

            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(observed)));
        });

        return (factory, observed);
    }

    private static HttpRequestMessage Request(string remoteIp)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, DiscoveryPath);
        request.Headers.Add("X-Test-Remote-Ip", remoteIp);
        request.Headers.Add("X-Test-Id", Guid.NewGuid().ToString("N"));
        return request;
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private sealed class RemoteIpStartupFilter(ConcurrentDictionary<string, string?> observed) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (HttpContext context, RequestDelegate nextDelegate) =>
            {
                if (IPAddress.TryParse(context.Request.Headers["X-Test-Remote-Ip"], out var remoteIp))
                {
                    context.Connection.RemoteIpAddress = remoteIp;
                }

                await nextDelegate(context);

                observed[context.Request.Headers["X-Test-Id"].ToString()] = context.Connection.RemoteIpAddress?.ToString();
            });

            next(app);
        };
    }
}
