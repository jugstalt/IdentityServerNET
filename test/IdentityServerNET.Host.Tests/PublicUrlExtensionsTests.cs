using IdentityServerNET.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding C2: links sent by mail (password reset, e-mail confirmation, e-mail change)
/// must not be built from the attacker-controllable request Host / X-Forwarded-Host when
/// <c>IdentityServer:PublicOrigin</c> is configured.
/// </summary>
public class PublicUrlExtensionsTests
{
    [Theory]
    [InlineData("https://id.example.com", "", "/Identity/Account/ResetPassword?code=abc", "https://id.example.com/Identity/Account/ResetPassword?code=abc")]
    [InlineData("https://id.example.com/", "", "/Identity/Account/ResetPassword?code=abc", "https://id.example.com/Identity/Account/ResetPassword?code=abc")]
    [InlineData("https://id.example.com:8443", "", "/Identity/Account/ConfirmEmail", "https://id.example.com:8443/Identity/Account/ConfirmEmail")]
    // PublicOrigin carries a base path, the proxy strips it (no PathBase inside the app)
    [InlineData("https://example.com/identity", "", "/Identity/Account/ConfirmEmail?userId=1", "https://example.com/identity/Identity/Account/ConfirmEmail?userId=1")]
    // App runs with PathBase (IDENTITYSERVER_APP_BASE_PATH) that matches PublicOrigin's path -> not doubled
    [InlineData("https://example.com/identity", "/identity", "/identity/Identity/Account/ConfirmEmail?userId=1", "https://example.com/identity/Identity/Account/ConfirmEmail?userId=1")]
    // Internal PathBase differs from the public path -> public path wins
    [InlineData("https://example.com/auth", "/internal", "/internal/Account/Manage?x=%2F", "https://example.com/auth/Account/Manage?x=%2F")]
    public void ToPublicUrl_Uses_PublicOrigin(string publicOrigin, string pathBase, string relativeUrl, string expected)
    {
        var result = PublicUrlExtensions.ToPublicUrl(
            new Uri(publicOrigin),
            pathBase == "" ? PathString.Empty : new PathString(pathBase),
            relativeUrl);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-uri")]
    [InlineData("ftp://id.example.com")]
    public void PublicOriginUri_Is_Null_For_Missing_Or_Invalid_Values(string? value)
    {
        Assert.Null(Config(value).PublicOriginUri());
    }

    [Fact]
    public void PublicPageUrl_Ignores_Request_Host_When_PublicOrigin_Is_Set()
    {
        var url = new RecordingUrlHelper(scheme: "http", host: "evil.tld");

        var link = url.PublicPageUrl(Config("https://id.example.com"), "/Account/ResetPassword", new { area = "Identity", code = "c" });

        Assert.Equal("https://id.example.com/Identity/Account/ResetPassword?code=c", link);
        Assert.DoesNotContain("evil.tld", link);
    }

    [Fact]
    public void PublicPageUrl_Falls_Back_To_Request_When_PublicOrigin_Is_Not_Set()
    {
        var url = new RecordingUrlHelper(scheme: "https", host: "request.host");

        var link = url.PublicPageUrl(Config(null), "/Account/ResetPassword", new { area = "Identity", code = "c" });

        Assert.Equal("https://request.host/Identity/Account/ResetPassword?code=c", link);
    }

    private static IConfiguration Config(string? publicOrigin)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["IdentityServer:PublicOrigin"] = publicOrigin })
            .Build();

    /// <summary>
    /// Minimal <see cref="IUrlHelper"/>: renders "/{area}{page}?code=.." and - like the real
    /// helper - makes it absolute with the *request* host when a protocol is passed.
    /// </summary>
    private sealed class RecordingUrlHelper : IUrlHelper
    {
        private readonly string _host;

        public RecordingUrlHelper(string scheme, string host)
        {
            _host = host;
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Scheme = scheme;
            httpContext.Request.Host = new HostString(host);
            ActionContext = new ActionContext(httpContext, new RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        }

        public ActionContext ActionContext { get; }

        public string? RouteUrl(UrlRouteContext routeContext)
        {
            var values = new RouteValueDictionary(routeContext.Values);
            var path = $"/{values["area"]}{values["page"]}?code={values["code"]}";

            return routeContext.Protocol is null
                ? path
                : $"{routeContext.Protocol}://{routeContext.Host ?? _host}{path}";
        }

        public string? Action(UrlActionContext actionContext) => throw new NotSupportedException();
        public string? Content(string? contentPath) => throw new NotSupportedException();
        public bool IsLocalUrl(string? url) => throw new NotSupportedException();
        public string? Link(string? routeName, object? values) => throw new NotSupportedException();
    }
}
