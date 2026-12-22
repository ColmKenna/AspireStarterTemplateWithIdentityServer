using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Email;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Pages.Account;

/// <summary>
///     Creates an account whose username is the email address. The page answers in the same way when the
///     address already has an account, and tells only the owner of the address, by email.
/// </summary>
[AllowAnonymous]
public sealed class RegisterModel(
    UserManager<ApplicationUser> userManager,
    AccountEmailSender emails,
    IOptions<AccountOptions> options) : PageModel
{
    [BindProperty] public InputModel Input { get; set; } = new();

    public string? ReturnUrl { get; private set; }
    public bool EmailSent { get; private set; }

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        if (!options.Value.AllowRegistration)
            context.Result = NotFound();
    }

    public void OnGet(string? returnUrl) => ReturnUrl = returnUrl;

    public async Task<IActionResult> OnPostAsync(string? returnUrl)
    {
        ReturnUrl = returnUrl;
        if (!ModelState.IsValid)
            return Page();

        string email = Input.Email.Trim();
        var user = new ApplicationUser { UserName = email, Email = email };

        // Checked before looking for an existing account, so a weak password gets the same answer either way.
        List<IdentityError> passwordErrors = [];
        foreach (IPasswordValidator<ApplicationUser> validator in userManager.PasswordValidators)
            passwordErrors.AddRange((await validator.ValidateAsync(userManager, user, Input.Password)).Errors);

        if (passwordErrors.Count > 0)
        {
            ModelState.AddModelError("Input.Password", AccountPageExtensions.Describe(passwordErrors));
            return Page();
        }

        IdentityResult result = await CreateAsync(user);
        if (result.Succeeded)
        {
            string code = AccountPageExtensions.EncodeToken(await userManager.GenerateEmailConfirmationTokenAsync(user));
            emails.SendConfirmation(email, this.AbsolutePageUrl("./ConfirmEmail", new { userId = user.Id, code, returnUrl }));
        }
        else if (result.Errors.All(IsDuplicate))
        {
            emails.SendAlreadyRegistered(
                email, this.AbsolutePageUrl("./Login"), this.AbsolutePageUrl("./ForgotPassword"));
        }
        else
        {
            ModelState.AddModelError("Input.Email",
                AccountPageExtensions.Describe(result.Errors.Where(error => !IsDuplicate(error))));
            return Page();
        }

        EmailSent = true;
        return Page();
    }

    private async Task<IdentityResult> CreateAsync(ApplicationUser user)
    {
        try
        {
            return await userManager.CreateAsync(user, Input.Password);
        }
        catch (DbUpdateException)
        {
            // Two requests for one address can both pass Identity's check. The username index stops the second.
            if (await userManager.Users.AsNoTracking()
                    .AnyAsync(other => other.NormalizedUserName == user.NormalizedUserName, HttpContext.RequestAborted))
                return IdentityResult.Failed(userManager.ErrorDescriber.DuplicateUserName(user.UserName!));
            throw;
        }
    }

    private static bool IsDuplicate(IdentityError error) =>
        error.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName);

    public sealed class InputModel : NewPasswordInput
    {
        [Required]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        [StringLength(256)]
        public string Email { get; set; } = string.Empty;
    }
}
