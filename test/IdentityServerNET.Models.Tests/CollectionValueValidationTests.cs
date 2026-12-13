using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Models.UserInteraction;
using Xunit;

namespace IdentityServerNET.Models.Tests;

/// <summary>
/// Security finding H2: server-side validation of the admin "Collections" values and the
/// encoding of <see cref="RazorHelpers.GetPropertyAttributes"/> (written with @Html.Raw).
/// </summary>
public class CollectionValueValidationTests
{
    [Theory]
    [InlineData("https://app.example.com/signin-oidc")]
    [InlineData("http://localhost:5000/callback")]
    [InlineData("https://app.example.com/cb?tenant=a&x=1")]
    [InlineData("com.example.app:/oauth2redirect")]     // native app, custom scheme (RFC 8252)
    [InlineData("urn:ietf:wg:oauth:2.0:oob")]
    public void RedirectUri_Accepts(string value)
    {
        Assert.Null(CollectionValueValidation.ValidateValue("RedirectUris", value));
        Assert.Null(CollectionValueValidation.ValidateValue("PostLogoutRedirectUris", value));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("JavaScript:alert(1)")]
    [InlineData("vbscript:msgbox(1)")]
    [InlineData("data:text/html;base64,PHNjcmlwdD4=")]
    [InlineData("file:///etc/passwd")]
    [InlineData("relative/path")]
    [InlineData("/signin-oidc")]
    [InlineData("https://app.example.com/cb#fragment")]
    [InlineData("https://app.example.com/ cb")]
    [InlineData("</textarea><script>alert(1)</script>")]
    [InlineData("https://app.example.com/\"><script>")]
    [InlineData("https://app.example.com/cb\u0000")]
    [InlineData("")]
    public void RedirectUri_Rejects(string value)
    {
        Assert.NotNull(CollectionValueValidation.ValidateValue("RedirectUris", value));
        Assert.NotNull(CollectionValueValidation.ValidateValue("PostLogoutRedirectUris", value));
    }

    [Theory]
    [InlineData("https://app.example.com")]
    [InlineData("http://localhost:5000")]
    [InlineData("https://app.example.com/")]
    public void CorsOrigin_Accepts(string value)
    {
        Assert.Null(CollectionValueValidation.ValidateValue("AllowedCorsOrigins", value));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("app.example.com")]
    [InlineData("ftp://app.example.com")]
    [InlineData("com.example.app:/cb")]
    [InlineData("https://user:pw@app.example.com")]
    [InlineData("<script>")]
    public void CorsOrigin_Rejects(string value)
    {
        Assert.NotNull(CollectionValueValidation.ValidateValue("AllowedCorsOrigins", value));
    }

    [Theory]
    [InlineData("IdentityProviderRestrictions", "Google")]
    [InlineData("AllowedUserDomains", "example.com")]
    [InlineData("UserClaims", "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name")]
    [InlineData("UserClaims", "role")]
    public void OtherCollections_AcceptPlainValues(string property, string value)
    {
        Assert.Null(CollectionValueValidation.ValidateValue(property, value));
    }

    [Theory]
    [InlineData("IdentityProviderRestrictions", "<img src=x onerror=alert(1)>")]
    [InlineData("AllowedUserDomains", "example.com\"onmouseover=\"alert(1)")]
    [InlineData("UserClaims", "</textarea><script>alert(1)</script>")]
    [InlineData("UserClaims", "a\u0007b")]
    public void OtherCollections_RejectMarkupAndControlChars(string property, string value)
    {
        Assert.NotNull(CollectionValueValidation.ValidateValue(property, value));
    }

    [Fact]
    public void Validate_ReturnsFirstError()
    {
        Assert.Null(CollectionValueValidation.Validate("RedirectUris", new[] { "https://a.example.com/cb" }));
        Assert.NotNull(CollectionValueValidation.Validate("RedirectUris", new[] { "https://a.example.com/cb", "javascript:x" }));
    }

    [Fact]
    public void RazorHelpers_GetPropertyAttributes_EncodesDisplayNameAndName()
    {
        var editorInfo = new EditorInfo("x\"><script>alert(1)</script>", "Mail\" onfocus=\"alert(1)", typeof(string))
        {
            EditorType = EditorType.EmailAddress | EditorType.Required
        };

        var attributes = RazorHelpers.GetPropertyAttributes(editorInfo);

        Assert.DoesNotContain("<script>", attributes);
        Assert.DoesNotContain("\" onfocus=\"", attributes);
        Assert.Contains("&quot; onfocus=&quot;", attributes);
        Assert.Contains("&lt;script&gt;", attributes);
    }
}
