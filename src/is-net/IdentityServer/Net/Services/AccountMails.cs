#nullable enable

using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.Tasks;

namespace IdentityServerNET.Services;

/// <summary>
/// Account mails sent by the self-registration flows (local registration and the confirmation step
/// of an external login).
/// <para>
/// Registration must not reveal whether an e-mail address already has an account: the page always
/// answers "check your inbox", and only the mailbox owner learns what happened - a confirmation
/// mail for a new (or still unconfirmed) account, an "account already exists" mail otherwise.
/// </para>
/// </summary>
public static class AccountMails
{
    // EmailSenderProxy selects the mail template by subject - keep these in sync with it.
    public const string ConfirmEmailSubject = "Confirm your email";
    public const string AccountExistsSubject = "Account already exists";

    public static async Task SendConfirmationAsync(
        UserManager<ApplicationUser> userManager,
        IEmailSender emailSender,
        IUrlHelper url,
        ApplicationUser user)
    {
        var userId = await userManager.GetUserIdAsync(user);
        var code = await userManager.GenerateEmailConfirmationTokenAsync(user);
        code = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(code));
        var callbackUrl = url.PublicPageUrl("/Account/ConfirmEmail", new { area = "Identity", userId, code });

        await emailSender.SendEmailAsync(user.Email ?? user.UserName ?? string.Empty, ConfirmEmailSubject,
            $"Please confirm your account by <a href='{HtmlEncoder.Default.Encode(callbackUrl ?? string.Empty)}'>clicking here</a>.");
    }

    public static Task SendAccountExistsAsync(IEmailSender emailSender, IUrlHelper url, string email)
    {
        var resetUrl = url.PublicPageUrl("/Account/ForgotPassword", new { area = "Identity" });

        return emailSender.SendEmailAsync(email, AccountExistsSubject,
            "Someone tried to create a new account with this e-mail address, but an account already exists. " +
            "If this was you, sign in with your existing account or " +
            $"<a href='{HtmlEncoder.Default.Encode(resetUrl ?? string.Empty)}'>reset your password</a>. " +
            "If it wasn't you, you can safely ignore this e-mail.");
    }

    /// <summary>
    /// Handles a registration attempt for an address that already has an account: re-sends the
    /// confirmation mail if the account is still unconfirmed, otherwise sends the "account already
    /// exists" notice. The caller must then answer exactly like for a new registration.
    /// </summary>
    public static async Task NotifyExistingAccountAsync(
        UserManager<ApplicationUser> userManager,
        IEmailSender emailSender,
        IUrlHelper url,
        ApplicationUser existingUser,
        string requestedEmail)
    {
        if (!await userManager.IsEmailConfirmedAsync(existingUser))
        {
            await SendConfirmationAsync(userManager, emailSender, url, existingUser);
        }
        else
        {
            await SendAccountExistsAsync(emailSender, url, existingUser.Email ?? requestedEmail);
        }
    }

    /// <summary>
    /// Finds an existing account for a registration e-mail, by e-mail or by user name (registration
    /// uses the e-mail as user name, but admin-created users may differ).
    /// </summary>
    public static async Task<ApplicationUser?> FindExistingAccountAsync(UserManager<ApplicationUser> userManager, string email)
        => await userManager.FindByEmailAsync(email) ?? await userManager.FindByNameAsync(email);

    /// <summary>
    /// Runs only the password policy validators. Password errors say nothing about whether the
    /// address is taken, so they may be shown - but they must be evaluated before the existence
    /// check, so a weak password gets the same answer for a new and for an existing address.
    /// </summary>
    public static async Task<IReadOnlyList<IdentityError>> ValidatePasswordAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        string password)
    {
        var errors = new List<IdentityError>();
        foreach (var validator in userManager.PasswordValidators)
        {
            var result = await validator.ValidateAsync(userManager, user, password);
            if (!result.Succeeded)
            {
                errors.AddRange(result.Errors);
            }
        }
        return errors;
    }

    /// <summary>
    /// Identity errors that would reveal an existing account (races between the existence check and
    /// the insert). They are never shown; the caller treats them like an existing account.
    /// </summary>
    public static bool RevealsExistingAccount(IEnumerable<IdentityError> errors)
        => errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateUserName)
                                  or nameof(IdentityErrorDescriber.DuplicateEmail));
}
