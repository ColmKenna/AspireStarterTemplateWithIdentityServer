using Duende.IdentityServer.Events;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Account;

// Reachable before sign-in by definition; exempt from the fallback policy.
[AllowAnonymous]
public sealed class LogoutModel(
    SignInManager<ApplicationUser> signInManager,
    IIdentityServerInteractionService interaction,
    IEventService events) : PageModel
{
    private readonly IEventService _events = events;
    private readonly IIdentityServerInteractionService _interaction = interaction;
    private readonly SignInManager<ApplicationUser> _signInManager = signInManager;

    [BindProperty] public string? LogoutId { get; set; }

    public string? PostLogoutRedirectUri { get; set; }

    public string? SignOutIFrameUrl { get; set; }

    public bool ShowLogoutPrompt { get; set; } = true;

    public async Task<IActionResult> OnGetAsync(string? logoutId)
    {
        LogoutId = logoutId;

        if (!string.IsNullOrEmpty(logoutId))
        {
            LogoutRequest? logoutContext =
                await _interaction.GetLogoutContextAsync(logoutId, HttpContext.RequestAborted);
            if (logoutContext?.ShowSignoutPrompt == false) return await CompleteSignOutAsync(logoutContext);
        }

        if (User?.Identity?.IsAuthenticated == true)
        {
            ShowLogoutPrompt = true;
            return Page();
        }

        ShowLogoutPrompt = false;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        LogoutRequest? logoutContext = !string.IsNullOrEmpty(LogoutId)
            ? await _interaction.GetLogoutContextAsync(LogoutId, HttpContext.RequestAborted)
            : null;

        return await CompleteSignOutAsync(logoutContext);
    }

    private async Task<IActionResult> CompleteSignOutAsync(LogoutRequest? logoutContext)
    {
        if (User?.Identity?.IsAuthenticated == true)
        {
            await _events.RaiseAsync(
                new UserLogoutSuccessEvent(User.GetSubjectId(), User.GetDisplayName()),
                HttpContext.RequestAborted);
            await _signInManager.SignOutAsync();
        }

        PostLogoutRedirectUri = logoutContext?.PostLogoutRedirectUri;
        SignOutIFrameUrl = logoutContext?.SignOutIFrameUrl;

        // If client applications have front-channel logout URLs registered, we must render
        // the page so the browser loads the notification iframe before leaving.
        if (!string.IsNullOrEmpty(SignOutIFrameUrl))
        {
            ShowLogoutPrompt = false;
            return Page();
        }

        if (PostLogoutRedirectUri is not null) return Redirect(PostLogoutRedirectUri);

        ShowLogoutPrompt = false;
        return Page();
    }
}