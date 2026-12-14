#nullable enable

using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.SecurityCheck;

/// <summary>
/// Lists the security checks (configuration and runtime observations). System administrators only:
/// it shows server-wide configuration, which realm administrators must not see.
/// </summary>
public class IndexModel : PageModel
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SecurityCheckService _securityCheck;
    private readonly SecurityObservations _observations;

    public IndexModel(
        UserManager<ApplicationUser> userManager,
        SecurityCheckService securityCheck,
        SecurityObservations observations)
    {
        _userManager = userManager;
        _securityCheck = securityCheck;
        _observations = observations;
    }

    public IReadOnlyList<SecurityCheckResult> Results { get; private set; } = [];

    public System.DateTimeOffset ObservedSince => _observations.Since;

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user is null || !user.IsSystemAdministrator())
        {
            return Forbid();
        }

        Results = await _securityCheck.GetResultsAsync();
        return Page();
    }
}
