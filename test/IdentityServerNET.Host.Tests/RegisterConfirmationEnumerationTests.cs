using System.Net;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// The register-confirmation page must not reveal whether an e-mail address belongs to an existing
/// account: it previously answered 404 "Unable to load user with email ..." for unknown addresses.
/// </summary>
[Collection(HostTestCollection.Name)]
public class RegisterConfirmationEnumerationTests
{
    private readonly HostApplicationFactory _factory;

    public RegisterConfirmationEnumerationTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Unknown_Email_Gets_The_Same_Confirmation_Page()
    {
        var client = _factory.CreateClient();

        using var response = await client.GetAsync(
            "/Identity/Account/RegisterConfirmation?email=" + WebUtility.UrlEncode($"nobody-{Guid.NewGuid():N}@example.com"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("Please check your email to confirm your account.", html);
        Assert.DoesNotContain("Unable to load user", html);
    }
}
