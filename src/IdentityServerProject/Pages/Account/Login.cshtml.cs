using System.ComponentModel.DataAnnotations;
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

// Reachable before sign-in by definition; exempt from the fallback policy.
[AllowAnonymous]
public sealed class LoginModel(
    SignInManager<ApplicationUser> signInManager,
    IIdentityServerInteractionService interaction,
    IEventService events,
    IOptions<AccountOptions> accountOptions,
    IOptions<EmailOptions> emailOptions) : PageModel
{
    private readonly IEventService _events = events;
    private readonly IIdentityServerInteractionService _interaction = interaction;
    private readonly SignInManager<ApplicationUser> _signInManager = signInManager;

    [BindProperty] public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; set; }
    public string? ErrorMessage { get; set; }
    public IReadOnlyList<AuthenticationScheme> ExternalProviders { get; private set; } = [];
    public bool AllowRegistration { get; } = accountOptions.Value.AllowRegistration;
    public bool AllowPasswordReset { get; } = emailOptions.Value.IsConfigured;

    public async Task OnGetAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        ExternalProviders = await _signInManager.GetExternalProvidersAsync();
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        ExternalProviders = await _signInManager.GetExternalProvidersAsync();

        if (!ModelState.IsValid) return Page();

        ApplicationUser? user = await _signInManager.UserManager.FindByNameAsync(Input.Username);

        if (user is not null)
        {
            SignInResult result = await _signInManager.PasswordSignInAsync(
                user, Input.Password, false, true);

            if (result.Succeeded)
            {
                await _events.RaiseAsync(new UserLoginSuccessEvent(Input.Username, user.Id, Input.Username),
                    HttpContext.RequestAborted);
                return this.RedirectAfterSignIn(_interaction, returnUrl);
            }

            if (result.RequiresTwoFactor)
                return RedirectToPage("./TwoFactor", new { returnUrl });
        }

        await _events.RaiseAsync(new UserLoginFailureEvent(Input.Username, "invalid credentials"),
            HttpContext.RequestAborted);

        // The same words whatever went wrong, so they don't show whether an account exists.
        ErrorMessage = AllowRegistration
            ? "Invalid username or password. If you have just registered, confirm your email address first."
            : "Invalid username or password.";
        return Page();
    }

    public sealed class InputModel
    {
        [Required] public string Username { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;
    }
}
