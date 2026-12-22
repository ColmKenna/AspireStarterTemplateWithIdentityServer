using System.Security.Claims;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Services;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace IdentityServerProject.Pages.Account;

/// <summary>
///     Signs in through a provider from <c>ExternalProviders</c>. A provider account is never linked to an
///     existing account because the addresses match. The user signs in first and links it on their
///     account page.
/// </summary>
[AllowAnonymous]
public sealed class ExternalLoginModel(
    SignInManager<ApplicationUser> signInManager,
    IIdentityServerInteractionService interaction,
    IEventService events,
    IOptions<AccountOptions> options) : PageModel
{
    public string? ReturnUrl { get; private set; }
    public string ErrorMessage { get; private set; } = string.Empty;

    public IActionResult OnGet() => RedirectToPage("./Login");

    public async Task<IActionResult> OnPostAsync(string? provider, string? returnUrl)
    {
        if (!(await signInManager.GetExternalProvidersAsync()).Any(scheme => scheme.Name == provider))
            return BadRequest();

        // Clears the result of an earlier attempt that was not finished.
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        AuthenticationProperties properties = signInManager.ConfigureExternalAuthenticationProperties(
            provider, Url.Page("./ExternalLogin", "Callback", new { returnUrl }));
        return Challenge(properties, provider!);
    }

    public async Task<IActionResult> OnGetCallbackAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;

        ExternalLoginInfo? login = await signInManager.GetExternalLoginInfoAsync();
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
        if (login is null)
            return Refuse("The other service did not sign you in. Try again, or use your password.");

        ApplicationUser? user = await signInManager.UserManager.FindByLoginAsync(login.LoginProvider, login.ProviderKey);
        if (user is null)
        {
            (user, string? error) = await CreateUserAsync(login);
            if (user is null)
                return Refuse(error!);
        }

        SignInResult result = await signInManager.ExternalLoginSignInAsync(
            login.LoginProvider, login.ProviderKey, isPersistent: false, bypassTwoFactor: false);

        if (result.RequiresTwoFactor)
            return RedirectToPage("./TwoFactor", new { returnUrl });

        if (!result.Succeeded)
        {
            await events.RaiseAsync(
                new UserLoginFailureEvent(user.UserName, "external sign-in not allowed"), HttpContext.RequestAborted);
            return Refuse("This account cannot sign in at the moment.");
        }

        await events.RaiseAsync(
            new UserLoginSuccessEvent(login.LoginProvider, login.ProviderKey, user.Id, user.UserName),
            HttpContext.RequestAborted);
        return this.RedirectAfterSignIn(interaction, returnUrl);
    }

    private async Task<(ApplicationUser? User, string? Error)> CreateUserAsync(ExternalLoginInfo login)
    {
        if (!options.Value.AllowRegistration)
            return (null, $"No account is linked to this {login.ProviderDisplayName} sign-in. " +
                          "Sign in with your password, then link it on your account page.");

        string? email = login.Principal.FindFirstValue("email");
        bool isVerified = string.Equals(
            login.Principal.FindFirstValue("email_verified"), "true", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(email) || !isVerified)
            return (null, $"{login.ProviderDisplayName} did not confirm your email address. " +
                          "Create an account with a password, then link it on your account page.");

        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true };
        IdentityResult created = await signInManager.UserManager.CreateAsync(user);
        if (!created.Succeeded)
            return (null, "Your email address already has an account, or cannot be used for one. " +
                          "If you have an account, sign in with your password, then link this sign-in on your account page.");

        (await signInManager.UserManager.AddLoginAsync(user, login)).EnsureSucceeded();
        return (user, null);
    }

    private PageResult Refuse(string message)
    {
        ErrorMessage = message;
        return Page();
    }
}
