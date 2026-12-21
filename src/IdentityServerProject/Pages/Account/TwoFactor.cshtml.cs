using System.ComponentModel.DataAnnotations;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace IdentityServerProject.Pages.Account;

/// <summary>The second step of a sign-in, after the password or an external provider was accepted.</summary>
[AllowAnonymous]
public sealed class TwoFactorModel(
    SignInManager<ApplicationUser> signInManager,
    IIdentityServerInteractionService interaction,
    IEventService events) : PageModel
{
    [BindProperty]
    [Required(ErrorMessage = "Enter a code.")]
    [StringLength(64)]
    public string Code { get; set; } = string.Empty;

    public string? ReturnUrl { get; private set; }
    public string? ErrorMessage { get; private set; }

    public async Task<IActionResult> OnGetAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        return await signInManager.GetTwoFactorAuthenticationUserAsync() is null
            ? RedirectToPage("./Login", new { returnUrl })
            : Page();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;

        ApplicationUser? user = await signInManager.GetTwoFactorAuthenticationUserAsync();
        if (user is null)
            return RedirectToPage("./Login", new { returnUrl });

        if (!ModelState.IsValid)
            return Page();

        SignInResult result = await SignInAsync(user);
        if (result.Succeeded)
        {
            await events.RaiseAsync(
                new UserLoginSuccessEvent(user.UserName, user.Id, user.UserName), HttpContext.RequestAborted);
            return this.RedirectAfterSignIn(interaction, returnUrl);
        }

        await events.RaiseAsync(
            new UserLoginFailureEvent(user.UserName, "invalid two-factor code"), HttpContext.RequestAborted);
        ErrorMessage = result.IsLockedOut
            ? "Too many attempts. Wait a few minutes, then start again."
            : "That code did not work. Check it and try again.";
        return Page();
    }

    private async Task<SignInResult> SignInAsync(ApplicationUser user)
    {
        // Identity checks this for authenticator codes but not for recovery codes.
        if (await signInManager.UserManager.IsLockedOutAsync(user))
            return SignInResult.LockedOut;

        return TwoFactorCode.TryParseAuthenticatorCode(Code, out string authenticatorCode)
            ? await signInManager.TwoFactorAuthenticatorSignInAsync(
                authenticatorCode, isPersistent: false, rememberClient: false)
            : await signInManager.TwoFactorRecoveryCodeSignInAsync(TwoFactorCode.NormalizeRecoveryCode(Code));
    }
}
