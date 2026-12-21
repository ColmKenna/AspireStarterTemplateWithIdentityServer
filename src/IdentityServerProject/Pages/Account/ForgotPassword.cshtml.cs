using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Account;

[AllowAnonymous]
public sealed class ForgotPasswordModel(
    UserManager<ApplicationUser> userManager,
    AccountEmailSender emails,
    IOptions<EmailOptions> options) : PageModel
{
    [BindProperty]
    [Required]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    [StringLength(256)]
    public string Email { get; set; } = string.Empty;

    public bool EmailSent { get; private set; }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!options.Value.IsConfigured)
            context.Result = NotFound();
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
            return Page();

        // Unconfirmed accounts are included. Using the link proves that the person owns the address.
        ApplicationUser? user = await userManager.FindByEmailAsync(Email.Trim());
        if (user?.Email is not null)
        {
            string code = AccountPageExtensions.EncodeToken(await userManager.GeneratePasswordResetTokenAsync(user));
            emails.SendPasswordReset(user.Email, this.AbsolutePageUrl("./ResetPassword", new { userId = user.Id, code }));
        }

        EmailSent = true;
        return Page();
    }
}
