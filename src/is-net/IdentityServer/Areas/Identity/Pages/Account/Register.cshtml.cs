using Duende.IdentityModel;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.UserInteraction;
using IdentityServerNET.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Identity.Pages.Account;

[AllowAnonymous]
public class RegisterModel : PageModel
{
    private readonly IConfiguration _configuration;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<RegisterModel> _logger;
    private readonly IEmailSender _emailSender;
    private readonly IUserStoreFactory _userStoreFactory;

    public RegisterModel(
        IConfiguration configuration,
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        ILogger<RegisterModel> logger,
        IEmailSender emailSender,
        IUserStoreFactory userStoreFactory)
    {
        _configuration = configuration;
        _userManager = userManager;
        _signInManager = signInManager;
        _logger = logger;
        _emailSender = emailSender;
        _userStoreFactory = userStoreFactory;
    }

    [BindProperty]
    public InputModel Input { get; set; }

    public string ReturnUrl { get; set; }

    public IList<AuthenticationScheme> ExternalLogins { get; set; }

    public class InputModel
    {
        [Required]
        [EmailAddress]
        [Display(Name = "Email *")]
        public string Email { get; set; }

        [Required]
        [Display(Name = "Given Name *")]
        public string GivenName { get; set; }

        [Required]
        [Display(Name = "Family Name *")]
        public string FamilyName { get; set; }

        //[Required]
        [Display(Name = "Company")]
        public string Company { get; set; }

        [Required]
        [StringLength(100, ErrorMessage = "The {0} must be at least {2} and at max {1} characters long.", MinimumLength = 6)]
        [DataType(DataType.Password)]
        [Display(Name = "Password *")]
        public string Password { get; set; }

        [DataType(DataType.Password)]
        [Display(Name = "Confirm password *")]
        [Compare("Password", ErrorMessage = "The password and confirmation password do not match.")]
        public string ConfirmPassword { get; set; }

        [Required]
        [Display(Name = "Promotion Code *")]
        public string PromotionCode { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(string returnUrl = null)
    {
        if (_configuration.DenyRegisterAccount())
        {
            return RedirectToPage("/");
        }

        ReturnUrl = returnUrl;
        ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string returnUrl = null)
    {
        if (_configuration.DenyRegisterAccount())
        {
            return RedirectToPage("/");
        }


        returnUrl = returnUrl ?? Url.Content("~/");
        ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();
        if (ModelState.IsValid)
        {
            var userDbContext = await _userStoreFactory.CreateUserDbContextInstance();
            var editor = userDbContext?.ContextConfiguration?.RegisterAccountEditor ?? new RegisterAccountEditor();

            if (!String.IsNullOrEmpty(editor.PromotionCode) &&
                editor.PromotionCode != Input.PromotionCode)
            {
                ModelState.AddModelError("PromotionCode", "Sorry, you are not allowed to register. Invalid/Wrong Promotion Code");
                return Page();
            }

            var user = new ApplicationUser
            {
                UserName = Input.Email,
                Email = Input.Email,
                Claims = new List<Claim>()
            };
            if (editor.ShowGivenName)
            {
                user.Claims.Add(new Claim(JwtClaimTypes.GivenName, Input.GivenName));
            }
            if (editor.ShowFamilyName)
            {
                user.Claims.Add(new Claim(JwtClaimTypes.FamilyName, Input.FamilyName));
            }
            if (editor.ShowCompany)
            {
                user.Claims.Add(new Claim("company", Input.Company));
            }

            // Password policy first: its errors are independent of whether the address is taken, so
            // they get the same answer for a new and an existing address (no enumeration).
            var passwordErrors = await AccountMails.ValidatePasswordAsync(_userManager, user, Input.Password);
            if (passwordErrors.Count > 0)
            {
                foreach (var error in passwordErrors)
                {
                    ModelState.AddModelError(string.Empty, error.Description);
                }
                return Page();
            }

            // Existing account: never say so on the page - the mailbox owner gets a mail instead and
            // the caller sees the same "check your inbox" page as for a new registration.
            var existingUser = await AccountMails.FindExistingAccountAsync(_userManager, Input.Email);
            if (existingUser != null)
            {
                // Comparable work to the new-account path (which hashes the password), so the
                // response time doesn't reveal the existing account either.
                _userManager.PasswordHasher.HashPassword(user, Input.Password);

                return await AnswerExistingAccountAsync(existingUser);
            }

            if (userDbContext is IUserDbContextPreActions)
            {
                user = await ((IUserDbContextPreActions)userDbContext).PreCreateAsync(user, new System.Threading.CancellationToken());
            }

            var result = await _userManager.CreateAsync(user, Input.Password);
            if (result.Succeeded)
            {
                _logger.LogInformation("User created a new account with password.");

                await AccountMails.SendConfirmationAsync(_userManager, _emailSender, Url, user);

                if (_userManager.Options.SignIn.RequireConfirmedAccount)
                {
                    return RedirectToPage("RegisterConfirmation", new { email = Input.Email });
                }
                else
                {
                    await _signInManager.SignInAsync(user, isPersistent: false);
                    return LocalRedirect(returnUrl);
                }
            }

            // Lost a race against a concurrent registration of the same address: same answer as above.
            if (AccountMails.RevealsExistingAccount(result.Errors))
            {
                existingUser = await AccountMails.FindExistingAccountAsync(_userManager, Input.Email);
                if (existingUser != null)
                {
                    return await AnswerExistingAccountAsync(existingUser);
                }
            }

            foreach (var error in result.Errors.Where(e => !AccountMails.RevealsExistingAccount(new[] { e })))
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }
            if (ModelState.ErrorCount == 0)
            {
                ModelState.AddModelError(string.Empty, "Registration failed.");
            }
        }


        // If we got this far, something failed, redisplay form
        return Page();
    }

    private async Task<IActionResult> AnswerExistingAccountAsync(ApplicationUser existingUser)
    {
        _logger.LogInformation("Registration attempt for an existing account; notifying the mailbox owner.");

        await AccountMails.NotifyExistingAccountAsync(_userManager, _emailSender, Url, existingUser, Input.Email);

        // Identical to the new-account answer when account confirmation is required (the default:
        // Program.cs sets RequireConfirmedAccount = true). Without required confirmation a new
        // account is signed in directly, which an existing one can't be - that mode can't hide it.
        return RedirectToPage("RegisterConfirmation", new { email = Input.Email });
    }
}
