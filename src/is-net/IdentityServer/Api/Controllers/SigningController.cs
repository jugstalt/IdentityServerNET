using IdentityServerNET.Authorization;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Services.Signing;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Specialized;
using System.Threading.Tasks;

namespace IdentityServer.Api.Controllers;

[Route("api/[controller]")]
// Cookie callers need the global signing-administrator role (see SigningApiAuthorization, finding C1).
[Authorize(AuthenticationSchemes = "Bearer-Signing,Identity.Application", Policy = SigningApiAuthorization.PolicyName)]
[ApiController]
public class SigningController : ControllerBase
{
    // Default ASP.NET Core antiforgery form field - required for cookie callers, never a claim.
    private const string AntiforgeryFormFieldName = "__RequestVerificationToken";

    private readonly CustomTokenService _customToken;

    public SigningController(CustomTokenService customToken)
    {
        _customToken = customToken;
    }

    [HttpPost]
    [ValidateAntiforgeryTokenIfCookieAuthenticated]
    async public Task<IActionResult> Post(int lifeTime = 3600)
    {
        try
        {
            if (!Request.HasFormContentType)
            {
                throw new StatusMessageException("No form data to sign");
            }

            NameValueCollection claims = new NameValueCollection();

            foreach (string formKey in Request.Form.Keys)
            {
                if (!formKey.Equals("lifetime", StringComparison.InvariantCultureIgnoreCase) &&
                    !formKey.Equals(AntiforgeryFormFieldName, StringComparison.Ordinal))
                {
                    claims[formKey] = Request.Form[formKey];
                }
            }

            var token = _customToken.CreateCustomToken(claims, lifeTime);
            var tokenString = await _customToken.CreateSecurityTokenAsync(token);

            //var jwtToken = await tokenString.ToValidatedJwtSecurityToken(token.Issuer);

            return new JsonResult(new
            {
                success = true,
                token = tokenString
            });
        }
        catch (StatusMessageException sme)
        {
            return new JsonResult(
                new
                {
                    success = false,
                    errorMessage = sme.Message
                });
        }
        catch /*(Exception ex)*/
        {
            return new JsonResult(
                new
                {
                    success = false,
                    errorMessage = "Internal error."
                });
        }
    }
}
