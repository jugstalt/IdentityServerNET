using System.Security.Claims;
using IdentityServerNET.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// <see cref="KnownPolicies.Forbidden"/> must be a registered policy (so using it never throws) that
/// no principal - anonymous or holding every role - can satisfy.
/// </summary>
public class ForbiddenPolicyTests
{
    private static IAuthorizationService CreateAuthorizationService()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options => options.AddForbiddenPolicy());
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    public static TheoryData<ClaimsPrincipal> Principals => new()
    {
        new ClaimsPrincipal(new ClaimsIdentity()),
        new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.Name, "admin"),
            new Claim(ClaimTypes.Role, ""),
            new Claim(ClaimTypes.Role, "user-administrator"),
        ], authenticationType: "test")),
    };

    [Theory]
    [MemberData(nameof(Principals))]
    public async Task Forbidden_Policy_Is_Never_Satisfied(ClaimsPrincipal user)
    {
        var result = await CreateAuthorizationService().AuthorizeAsync(user, resource: null, KnownPolicies.Forbidden);

        Assert.False(result.Succeeded);
    }
}
