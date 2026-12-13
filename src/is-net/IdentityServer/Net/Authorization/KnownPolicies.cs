using Microsoft.AspNetCore.Authorization;

namespace IdentityServerNET.Authorization;

static public class KnownPolicies
{
    /// <summary>
    /// A policy that is never satisfied - used to switch off whole UI areas via configuration
    /// (Deny*). Anonymous callers are challenged (login), authenticated callers get 403/AccessDenied.
    /// Replaces the former "_forbidden" convention, which referenced an unregistered policy and only
    /// "denied" by throwing (HTTP 500), and the registered-but-unused <c>RequireRole("")</c> variant.
    /// </summary>
    public const string Forbidden = "forbidden";

    static public AuthorizationOptions AddForbiddenPolicy(this AuthorizationOptions options)
    {
        options.AddPolicy(Forbidden, policy => policy.RequireAssertion(_ => false));
        return options;
    }
}
