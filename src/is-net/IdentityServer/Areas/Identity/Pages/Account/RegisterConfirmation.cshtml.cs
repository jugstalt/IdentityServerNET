using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServer.Areas.Identity.Pages.Account;

[AllowAnonymous]
public class RegisterConfirmationModel : PageModel
{
    public string Email { get; set; }

    public bool DisplayConfirmAccountLink { get; set; }

    public string EmailConfirmationUrl { get; set; }

    public IActionResult OnGet(string email)
    {
        if (email == null)
        {
            return RedirectToPage("/Index");
        }

        // Deliberately no user lookup: answering "not found" for an unknown address would let anyone
        // probe which e-mail addresses are registered. Every caller gets the same "check your mail"
        // page. (The template's dev-only "click here to confirm" shortcut was dead code - always
        // disabled - and has been removed together with the lookup it needed.)
        Email = email;
        DisplayConfirmAccountLink = false;

        return Page();
    }
}
