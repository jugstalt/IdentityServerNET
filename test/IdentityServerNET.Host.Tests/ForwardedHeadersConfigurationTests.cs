using System.Net;
using IdentityServer.Net.Middleware;
using IdentityServerNET.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding C2: forwarded headers are trusted from configured proxies only, the issuer
/// comes from configuration and the effective host is checked against PublicOrigin.
/// </summary>
public class ForwardedHeadersConfigurationTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static ForwardedHeadersOptions Apply(IConfiguration config)
        => new ForwardedHeadersOptions().ApplyIdentityServerConfiguration(config);

    #region ForwardedHeadersOptions

    [Fact]
    public void Strict_Trusts_Loopback_Only()
    {
        var options = Apply(Config(("IdentityServer:Security:Mode", "Strict")));

        Assert.Equal(ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost, options.ForwardedHeaders);
        Assert.Equal([IPAddress.IPv6Loopback], options.KnownProxies);
        Assert.Equal([System.Net.IPNetwork.Parse("127.0.0.0/8")], options.KnownIPNetworks);
        Assert.Equal(1, options.ForwardLimit);
    }

    [Fact]
    public void Compatible_Default_Trusts_Loopback_And_Private_Networks()
    {
        var options = Apply(Config());

        Assert.Equal([IPAddress.IPv6Loopback], options.KnownProxies);
        foreach (var network in new[] { "127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7" })
        {
            Assert.Contains(System.Net.IPNetwork.Parse(network), options.KnownIPNetworks);
        }

        Assert.True(options.IsTrustedProxy(IPAddress.Parse("10.244.1.7")));
        Assert.True(options.IsTrustedProxy(IPAddress.Parse("::ffff:172.18.0.2")));
        Assert.False(options.IsTrustedProxy(IPAddress.Parse("203.0.113.5")));
    }

    [Fact]
    public void Compatible_With_Configured_Networks_Does_Not_Add_Private_Networks()
    {
        var options = Apply(Config(("IdentityServer:ForwardedHeaders:KnownNetworks", "10.1.0.0/16")));

        Assert.Contains(System.Net.IPNetwork.Parse("10.1.0.0/16"), options.KnownIPNetworks);
        Assert.DoesNotContain(System.Net.IPNetwork.Parse("10.0.0.0/8"), options.KnownIPNetworks);
        Assert.DoesNotContain(System.Net.IPNetwork.Parse("192.168.0.0/16"), options.KnownIPNetworks);
    }

    [Fact]
    public void KnownProxies_And_KnownNetworks_From_Separated_String()
    {
        var options = Apply(Config(
            ("IdentityServer:ForwardedHeaders:KnownProxies", "10.0.0.1, 10.0.0.2;fd00::1"),
            ("IdentityServer:ForwardedHeaders:KnownNetworks", "172.16.0.0/12")));

        Assert.Contains(IPAddress.Parse("10.0.0.1"), options.KnownProxies);
        Assert.Contains(IPAddress.Parse("10.0.0.2"), options.KnownProxies);
        Assert.Contains(IPAddress.Parse("fd00::1"), options.KnownProxies);
        Assert.Contains(IPAddress.IPv6Loopback, options.KnownProxies); // loopback stays trusted
        Assert.Contains(System.Net.IPNetwork.Parse("172.16.0.0/12"), options.KnownIPNetworks);
        Assert.Contains(System.Net.IPNetwork.Parse("127.0.0.0/8"), options.KnownIPNetworks);
    }

    [Fact]
    public void KnownNetworks_From_Array()
    {
        var options = Apply(Config(
            ("IdentityServer:ForwardedHeaders:KnownNetworks:0", "10.0.0.0/8"),
            ("IdentityServer:ForwardedHeaders:KnownNetworks:1", "192.168.0.0/16")));

        Assert.Contains(System.Net.IPNetwork.Parse("10.0.0.0/8"), options.KnownIPNetworks);
        Assert.Contains(System.Net.IPNetwork.Parse("192.168.0.0/16"), options.KnownIPNetworks);
    }

    [Fact]
    public void Invalid_Entries_Are_Ignored()
    {
        var options = Apply(Config(
            ("IdentityServer:Security:Mode", "Strict"),
            ("IdentityServer:ForwardedHeaders:KnownProxies", "not-an-ip"),
            ("IdentityServer:ForwardedHeaders:KnownNetworks", "10.0.0.0/99")));

        Assert.Single(options.KnownProxies);
        Assert.Single(options.KnownIPNetworks);
    }

    [Fact]
    public void TrustAllProxies_Clears_Known_Lists()
    {
        var options = Apply(Config(
            ("IdentityServer:ForwardedHeaders:TrustAllProxies", "true"),
            ("IdentityServer:ForwardedHeaders:KnownProxies", "10.0.0.1")));

        Assert.Empty(options.KnownProxies);
        Assert.Empty(options.KnownIPNetworks);
    }

    [Fact]
    public void ForwardLimit_Is_Configurable()
    {
        Assert.Equal(2, Apply(Config(("IdentityServer:ForwardedHeaders:ForwardLimit", "2"))).ForwardLimit);
        Assert.Equal(1, Apply(Config(("IdentityServer:ForwardedHeaders:ForwardLimit", "0"))).ForwardLimit);
    }

    #endregion

    #region IssuerUri

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, "https://id.example.com", "https://id.example.com")]
    [InlineData(null, "https://id.example.com/", "https://id.example.com")]
    [InlineData(null, "https://example.com/identity/", "https://example.com/identity")]
    [InlineData("https://issuer.example.com", "https://id.example.com", "https://issuer.example.com")]
    [InlineData(null, "not-a-uri", null)]
    public void IssuerUri_From_Configuration(string? issuerUri, string? publicOrigin, string? expected)
    {
        var config = Config(("IdentityServer:IssuerUri", issuerUri), ("IdentityServer:PublicOrigin", publicOrigin));

        Assert.Equal(expected, config.IdentityServerIssuerUri());
    }

    #endregion

    #region Host filtering

    [Fact]
    public void HostFilter_Allows_PublicOrigin_Loopback_And_Additional_Hosts()
    {
        var hosts = PublicOriginHostFilteringMiddleware.GetAllowedHosts(Config(
            ("IdentityServer:PublicOrigin", "https://id.example.com:8443/identity"),
            ("IdentityServer:AllowedHosts", "identityserver;*.internal.example.com")));

        Assert.NotNull(hosts);
        Assert.Equal(
            ["id.example.com", "localhost", "127.0.0.1", "[::1]", "identityserver", "*.internal.example.com"],
            hosts!.Select(h => h.Value));
    }

    [Theory]
    [InlineData(null, null, null)]                                  // no PublicOrigin
    [InlineData("https://id.example.com", "*", null)]               // explicit opt-out
    [InlineData("https://id.example.com", null, "id.example.com")]  // built-in AllowedHosts wins
    public void HostFilter_Is_Disabled(string? publicOrigin, string? additionalHosts, string? aspNetAllowedHosts)
    {
        var hosts = PublicOriginHostFilteringMiddleware.GetAllowedHosts(Config(
            ("IdentityServer:PublicOrigin", publicOrigin),
            ("IdentityServer:AllowedHosts", additionalHosts),
            ("AllowedHosts", aspNetAllowedHosts)));

        Assert.Null(hosts);
    }

    [Fact]
    public void HostFilter_Ip_PublicOrigin()
    {
        var hosts = PublicOriginHostFilteringMiddleware.GetAllowedHosts(Config(("IdentityServer:PublicOrigin", "http://[fd00::5]:8080")));

        Assert.Contains("[fd00::5]", hosts!.Select(h => h.Value));
    }

    #endregion
}
