using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using IdentityServerNET.Services.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// IdentityServer:Security:Mode=Compatible (the default when nothing is configured): existing
/// installations keep working after the security update - reverse proxies in private networks are
/// trusted, host filtering only reports, the issuer is derived from the request - and everything
/// that should be tightened is recorded for the admin security check.
/// </summary>
[Collection(HostTestCollection.Name)]
public class CompatibleSecurityModeTests
{
    private const string PublicOrigin = "https://id.example.com";
    private const string DiscoveryPath = "/.well-known/openid-configuration";

    private readonly HostApplicationFactory _factory;

    public CompatibleSecurityModeTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Proxy_In_Private_Network_Is_Trusted_Without_Configuration()
    {
        var (factory, observed) = CreateFactory();
        using var _ = factory;
        var client = factory.CreateClient();

        using var request = Request("10.244.3.17");
        request.Headers.Add("X-Forwarded-For", "198.51.100.7");
        request.Headers.Add("X-Forwarded-Host", "id.example.com");
        request.Headers.Add("X-Forwarded-Proto", "https");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var discovery = await ReadJsonAsync(response);
        Assert.Equal(PublicOrigin, discovery.GetProperty("issuer").GetString());
        Assert.StartsWith("https://id.example.com/", discovery.GetProperty("jwks_uri").GetString());
        Assert.Equal("198.51.100.7", observed[request.Headers.GetValues("X-Test-Id").Single()]);

        Assert.Empty(factory.Services.GetRequiredService<SecurityObservations>().UntrustedForwarders);
    }

    [Fact]
    public async Task Forwarded_Headers_From_Public_Address_Are_Ignored_And_Reported()
    {
        var (factory, observed) = CreateFactory();
        using var _ = factory;
        var client = factory.CreateClient();

        using var request = Request("203.0.113.5");
        request.Headers.Add("X-Forwarded-For", "127.0.0.1");
        request.Headers.Add("X-Forwarded-Host", "evil.tld");

        using var response = await client.SendAsync(request);

        Assert.Equal("203.0.113.5", observed[request.Headers.GetValues("X-Test-Id").Single()]);
        Assert.Contains(factory.Services.GetRequiredService<SecurityObservations>().UntrustedForwarders,
            o => o.Value == "203.0.113.5");
    }

    [Fact]
    public async Task Foreign_Host_Is_Not_Rejected_But_Reported()
    {
        var (factory, _) = CreateFactory();
        using var __ = factory;
        var client = factory.CreateClient();

        using var request = Request("10.1.2.3");
        request.Headers.Host = "identityserver:8080";

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // issuer derived from the request, as in earlier versions
        var discovery = await ReadJsonAsync(response);
        Assert.Equal("http://identityserver:8080", discovery.GetProperty("issuer").GetString());

        var observations = factory.Services.GetRequiredService<SecurityObservations>();
        Assert.Contains(observations.ForeignHosts, o => o.Value == "identityserver:8080");
        Assert.Contains(observations.RequestIssuers, o => o.Value == "http://identityserver:8080");
    }

    [Fact]
    public async Task Configured_AllowedHosts_Activate_Blocking_In_Compatible_Mode()
    {
        var (factory, _) = CreateFactory(("IdentityServer:AllowedHosts", "identityserver"));
        using var __ = factory;
        var client = factory.CreateClient();

        using var allowed = Request("10.1.2.3");
        allowed.Headers.Host = "identityserver";
        using (var response = await client.SendAsync(allowed))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var foreign = Request("10.1.2.3");
        foreign.Headers.Host = "other-host";
        using (var response = await client.SendAsync(foreign))
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
    }

    [Fact]
    public async Task Configured_IssuerUri_Is_Used_In_Compatible_Mode()
    {
        var (factory, _) = CreateFactory(("IdentityServer:IssuerUri", "https://legacy.example.com/"));
        using var __ = factory;
        var client = factory.CreateClient();

        using var request = Request("10.1.2.3");
        request.Headers.Host = "identityserver:8080";
        using var response = await client.SendAsync(request);

        var discovery = await ReadJsonAsync(response);
        Assert.Equal("https://legacy.example.com/", discovery.GetProperty("issuer").GetString());
        Assert.Empty(factory.Services.GetRequiredService<SecurityObservations>().RequestIssuers);
    }

    [Fact]
    public async Task Csp_Blocks_Inline_Scripts_Unless_Explicitly_Allowed()
    {
        var (strictCsp, _) = CreateFactory();
        using (strictCsp)
        {
            var csp = await GetLoginCspAsync(strictCsp);
            Assert.DoesNotContain("unsafe-inline", Directive(csp, "script-src"));
        }

        var (inlineCsp, _) = CreateFactory(("IdentityServer:Security:AllowInlineScripts", "true"));
        using (inlineCsp)
        {
            var csp = await GetLoginCspAsync(inlineCsp);
            Assert.Equal("script-src 'self' 'unsafe-inline'", Directive(csp, "script-src"));
        }
    }

    [Fact]
    public async Task Security_Check_Reports_Compatible_Defaults()
    {
        var (factory, _) = CreateFactory(("IdentityServer:ForwardedHeaders:KnownNetworks", ""));
        using var __ = factory;

        using var scope = factory.Services.CreateScope();
        var results = await scope.ServiceProvider.GetRequiredService<SecurityCheckService>().GetResultsAsync();

        Assert.Equal(SecurityCheckStatus.Info, results.Single(r => r.Id == "mode").Status);
        Assert.Equal(SecurityCheckStatus.Info, results.Single(r => r.Id == "trusted-proxies").Status);
        Assert.Equal(SecurityCheckStatus.Info, results.Single(r => r.Id == "host-filter").Status);
        Assert.Equal(SecurityCheckStatus.Info, results.Single(r => r.Id == "issuer").Status);
        Assert.Equal(SecurityCheckStatus.Ok, results.Single(r => r.Id == "inline-scripts").Status);
    }

    [Fact]
    public async Task Security_Check_Is_Ok_In_Strict_Mode()
    {
        using var scope = _factory.Services.CreateScope();
        var results = await scope.ServiceProvider.GetRequiredService<SecurityCheckService>().GetResultsAsync();

        Assert.Equal(SecurityCheckStatus.Ok, results.Single(r => r.Id == "mode").Status);
        Assert.Equal(SecurityCheckStatus.Ok, results.Single(r => r.Id == "issuer").Status);
        Assert.Equal(SecurityCheckStatus.Ok, results.Single(r => r.Id == "public-origin").Status);
    }

    [Fact]
    public async Task Security_Check_Warns_When_Request_Issuer_Differs_From_PublicOrigin()
    {
        var (factory, _) = CreateFactory();
        using var __ = factory;
        var client = factory.CreateClient();

        using var request = Request("10.1.2.3");
        request.Headers.Host = "ID.Example.com";
        using (await client.SendAsync(request)) { }

        using var scope = factory.Services.CreateScope();
        var issuer = (await scope.ServiceProvider.GetRequiredService<SecurityCheckService>().GetResultsAsync())
            .Single(r => r.Id == "issuer");

        // http://id.example.com (request) != https://id.example.com (PublicOrigin)
        Assert.Equal(SecurityCheckStatus.Warning, issuer.Status);
        Assert.Contains(issuer.Details!, d => d.StartsWith("http://id.example.com", StringComparison.Ordinal));
    }

    #region Helpers

    private (WebApplicationFactory<Program> Factory, ConcurrentDictionary<string, string?> Observed) CreateFactory(
        params (string Key, string Value)[] settings)
    {
        var observed = new ConcurrentDictionary<string, string?>();

        var factory = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("IdentityServer:Security:Mode", "Compatible");
            b.UseSetting("IdentityServer:PublicOrigin", PublicOrigin);
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }

            b.ConfigureTestServices(s => s.AddSingleton<IStartupFilter>(new RemoteIpStartupFilter(observed)));
        });

        return (factory, observed);
    }

    private static HttpRequestMessage Request(string remoteIp, string path = DiscoveryPath)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("X-Test-Remote-Ip", remoteIp);
        request.Headers.Add("X-Test-Id", Guid.NewGuid().ToString("N"));
        return request;
    }

    private static async Task<string> GetLoginCspAsync(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var request = Request("127.0.0.1", "/Account/Login");
        request.Headers.Host = "localhost";
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.GetValues("Content-Security-Policy").Single();
    }

    private static string Directive(string csp, string name)
        => csp.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Single(d => d.StartsWith(name + " ", StringComparison.Ordinal));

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

    #endregion
}
