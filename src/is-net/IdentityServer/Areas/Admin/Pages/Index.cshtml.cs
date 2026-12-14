using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Security;
using IdentityServerNET.Extensions;
using IdentityServerNET.Services.Security;
using System.Linq;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin;

public class IndexModel : PageModel
{
    public IndexModel(
        UserManager<ApplicationUser> userManager,
        IUserDbContext userDbContext = null,
        IRoleDbContext roleDbContext = null,
        IResourceDbContext resourceDbContxt = null,
        IClientDbContext clientDbContext = null,
        ILoginBotDetection loginBotDetection = null,
        SecurityCheckService securityCheck = null)
    {
        _userManager = userManager;
        _securityCheck = securityCheck;

        this.HasUserDb = userDbContext != null;
        this.HasRoleDb = roleDbContext != null;
        this.HasResourceDb = resourceDbContxt != null;
        this.HasClientDb = clientDbContext != null;
        this.HasBotDetection = loginBotDetection != null;
    }

    private UserManager<ApplicationUser> _userManager;
    private SecurityCheckService _securityCheck;

    public bool HasUserDb { get; private set; }
    public bool HasRoleDb { get; private set; }
    public bool HasResourceDb { get; private set; }
    public bool HasClientDb { get; private set; }
    public bool HasBotDetection { get; private set; }

    public ApplicationUser ApplicationUser;

    public bool IsSystemAdministrator { get; private set; }
    public int SecurityWarnings { get; private set; }
    public int SecurityRecommendations { get; private set; }

    async public Task OnGetAsync()
    {
        this.ApplicationUser = await _userManager.GetUserAsync(this.User);
        this.IsSystemAdministrator = this.ApplicationUser.IsSystemAdministrator();

        if (this.IsSystemAdministrator && _securityCheck != null)
        {
            var results = await _securityCheck.GetResultsAsync();
            this.SecurityWarnings = results.Count(r => r.Status == SecurityCheckStatus.Warning);
            this.SecurityRecommendations = results.Count(r => r.Status == SecurityCheckStatus.Info);
        }
    }
}
