using IdentityServerProject.Data;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Account;

[AllowAnonymous]
public sealed class ResetPasswordModel(
    UserManager<ApplicationUser> userManager,
    IUserDetailsService userDetails) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? UserId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Code { get; set; }
    [BindProperty] public NewPasswordInput Input { get; set; } = new();

    public bool LinkRejected { get; private set; }
    public bool PasswordChanged { get; private set; }

    public void OnGet() => LinkRejected = string.IsNullOrEmpty(UserId) || string.IsNullOrEmpty(Code);

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return Page();

        ApplicationUser? user = string.IsNullOrEmpty(UserId) ? null : await userManager.FindByIdAsync(UserId);
        if (user is null)
        {
            LinkRejected = true;
            return Page();
        }

        // Only saved if the reset below succeeds. The link was sent to this address, so using it confirms it.
        user.EmailConfirmed = true;
        IdentityResult result = await userManager.ResetPasswordAsync(
            user, AccountPageExtensions.DecodeToken(Code), Input.Password);

        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken)))
        {
            LinkRejected = true;
            return Page();
        }

        if (!result.Succeeded)
        {
            ModelState.AddModelError("Input.Password", AccountPageExtensions.Describe(result.Errors));
            return Page();
        }

        // Someone else may know the old password, so end every session and token issued with it.
        await userDetails.RevokeUserAccessAsync(new UserActionContext(IdentityServerProject.Services.Users.UserId.Create(user.Id), null), cancellationToken);

        PasswordChanged = true;
        return Page();
    }
}
