using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Account.Manage;

/// <summary>A signed-in user's own security settings. The fallback policy requires sign-in.</summary>
public sealed class IndexModel(
    SignInManager<ApplicationUser> signInManager,
    ISecurityStampCacheInvalidator stampCache) : PageModel
{
    private readonly UserManager<ApplicationUser> _userManager = signInManager.UserManager;

    [BindProperty] public string? Code { get; set; }
    [TempData] public string? StatusMessage { get; set; }
    [TempData] public string? ErrorMessage { get; set; }

    public string? UserName { get; private set; }
    public bool TwoFactorEnabled { get; private set; }
    public int RecoveryCodesLeft { get; private set; }
    public IReadOnlyList<string> RecoveryCodes { get; private set; } = [];
    public IList<UserLoginInfo> Logins { get; private set; } = [];
    public IReadOnlyList<AuthenticationScheme> OtherProviders { get; private set; } = [];

    /// <summary>False when it is the only way this user can sign in.</summary>
    public bool CanRemoveLogin { get; private set; }

    public Task<IActionResult> OnGetAsync() => WithUserAsync(ShowAsync);

    public Task<IActionResult> OnPostNewRecoveryCodesAsync() => WithUserAsync(async user =>
    {
        if (!await VerifyCodeAsync(user))
            return RedirectToPage();

        RecoveryCodes = [.. (await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(
            user, EnableAuthenticatorModel.RecoveryCodeCount))!];
        return await ShowAsync(user);
    });

    public Task<IActionResult> OnPostDisableTwoFactorAsync(CancellationToken cancellationToken) => WithUserAsync(async user =>
    {
        if (!await VerifyCodeAsync(user))
            return RedirectToPage();

        (await _userManager.SetTwoFactorEnabledAsync(user, false)).EnsureSucceeded();
        (await _userManager.ResetAuthenticatorKeyAsync(user)).EnsureSucceeded();
        await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
        StatusMessage = "Two-factor sign-in is off.";
        return RedirectToPage();
    });

    public Task<IActionResult> OnPostLinkLoginAsync(string? provider) => WithUserAsync(async user =>
    {
        if (!(await signInManager.GetExternalProvidersAsync()).Any(scheme => scheme.Name == provider))
            return BadRequest();

        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        // The user id is checked on return, so a link cannot be completed in someone else's session.
        AuthenticationProperties properties = signInManager.ConfigureExternalAuthenticationProperties(
            provider, Url.Page("./Index", "LinkLoginCallback"), user.Id);
        return Challenge(properties, provider!);
    });

    public Task<IActionResult> OnGetLinkLoginCallbackAsync(CancellationToken cancellationToken) => WithUserAsync(async user =>
    {
        ExternalLoginInfo? login = await signInManager.GetExternalLoginInfoAsync(user.Id);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        if (login is null)
            ErrorMessage = "The other service did not sign you in, so nothing was linked.";
        else if (!(await _userManager.AddLoginAsync(user, login)).Succeeded)
            ErrorMessage = $"This {login.ProviderDisplayName} account is already linked to an account.";
        else
        {
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            StatusMessage = $"You can now sign in with {login.ProviderDisplayName}.";
        }

        return RedirectToPage();
    });

    public Task<IActionResult> OnPostRemoveLoginAsync(string? provider, string? key, CancellationToken cancellationToken) =>
        WithUserAsync(async user =>
        {
            if (string.IsNullOrEmpty(provider) || string.IsNullOrEmpty(key))
                return BadRequest();

            if (!CanRemove(user, await _userManager.GetLoginsAsync(user)))
            {
                ErrorMessage = "This is the only way you can sign in. Set a password first.";
                return RedirectToPage();
            }

            (await _userManager.RemoveLoginAsync(user, provider, key)).EnsureSucceeded();
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            StatusMessage = "The sign-in was removed.";
            return RedirectToPage();
        });

    private async Task<IActionResult> WithUserAsync(Func<ApplicationUser, Task<IActionResult>> action) =>
        await _userManager.GetUserAsync(User) is { } user ? await action(user) : Challenge();

    private async Task<IActionResult> ShowAsync(ApplicationUser user)
    {
        UserName = user.UserName;
        TwoFactorEnabled = user.TwoFactorEnabled;
        RecoveryCodesLeft = TwoFactorEnabled ? await _userManager.CountRecoveryCodesAsync(user) : 0;
        Logins = await _userManager.GetLoginsAsync(user);
        CanRemoveLogin = CanRemove(user, Logins);
        OtherProviders = (await signInManager.GetExternalProvidersAsync())
            .Where(provider => Logins.All(login => login.LoginProvider != provider.Name))
            .ToList();
        return Page();
    }

    /// <summary>
    ///     Asks for a code again before weakening the account, so an unattended browser is not enough.
    ///     Wrong codes count towards lockout, as they do at sign-in.
    /// </summary>
    private async Task<bool> VerifyCodeAsync(ApplicationUser user)
    {
        if (!user.TwoFactorEnabled)
            return false;

        if (await _userManager.IsLockedOutAsync(user))
        {
            ErrorMessage = "Too many attempts. Wait a few minutes, then try again.";
            return false;
        }

        string input = Code ?? string.Empty;
        bool isValid = TwoFactorCode.TryParseAuthenticatorCode(input, out string authenticatorCode)
            ? await _userManager.VerifyTwoFactorTokenAsync(
                user, TokenOptions.DefaultAuthenticatorProvider, authenticatorCode)
            : (await _userManager.RedeemTwoFactorRecoveryCodeAsync(
                user, TwoFactorCode.NormalizeRecoveryCode(input))).Succeeded;

        if (isValid)
        {
            await _userManager.ResetAccessFailedCountAsync(user);
            return true;
        }

        await _userManager.AccessFailedAsync(user);
        ErrorMessage = "That code did not work, so nothing was changed.";
        return false;
    }

    private static bool CanRemove(ApplicationUser user, IList<UserLoginInfo> logins) =>
        user.PasswordHash is not null || logins.Count > 1;
}
