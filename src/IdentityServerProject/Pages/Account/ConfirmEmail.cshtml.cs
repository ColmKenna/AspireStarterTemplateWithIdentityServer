using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Account;

/// <summary>
///     Confirms an address when the user presses the button. Opening the link is not enough, because mail
///     scanners open links too.
/// </summary>
[AllowAnonymous]
public sealed class ConfirmEmailModel(UserManager<ApplicationUser> userManager) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }

    /// <summary>Null until the user presses the button.</summary>
    public bool? Confirmed { get; private set; }

    public void OnGet()
    {
    }

    public async Task OnPostAsync()
    {
        ApplicationUser? user = string.IsNullOrEmpty(UserId) ? null : await userManager.FindByIdAsync(UserId);
        Confirmed = user is not null &&
                    (await userManager.ConfirmEmailAsync(user, AccountPageExtensions.DecodeToken(Code))).Succeeded;
    }
}
