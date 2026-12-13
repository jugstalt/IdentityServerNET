using IdentityServer.Areas.Admin.Pages.DataTransfer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// The DataTransfer page checks each area against an admin policy by name. A typo or a renamed
/// policy would make AuthorizeAsync throw (or, worse, silently skip) - pin that the real host
/// registers every policy the page uses.
/// </summary>
[Collection(HostTestCollection.Name)]
public class DataTransferPolicyRegistrationTests
{
    private readonly HostApplicationFactory _factory;

    public DataTransferPolicyRegistrationTests(HostApplicationFactory factory) => _factory = factory;

    [Theory]
    [InlineData(DataTransferSections.UserPolicy)]
    [InlineData(DataTransferSections.RolePolicy)]
    [InlineData(DataTransferSections.ClientPolicy)]
    [InlineData(DataTransferSections.ResourcePolicy)]
    public async Task Host_RegistersAreaPolicy(string policyName)
    {
        var provider = _factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        Assert.NotNull(await provider.GetPolicyAsync(policyName));
    }
}
