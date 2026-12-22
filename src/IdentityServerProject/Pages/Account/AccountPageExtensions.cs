using System.Text;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;

namespace IdentityServerProject.Pages.Account;

internal static class AccountPageExtensions
{
    /// <summary>
    ///     Continues to <paramref name="returnUrl" /> when it belongs to this site or to a sign-in request
    ///     from a registered client, and otherwise to the home page.
    /// </summary>
    public static IActionResult RedirectAfterSignIn(
        this PageModel page,
        IIdentityServerInteractionService interaction,
        string? returnUrl) =>
        new RedirectResult(
            returnUrl is not null && (interaction.IsValidReturnUrl(returnUrl) || page.Url.IsLocalUrl(returnUrl))
                ? returnUrl
                : "~/");

    /// <summary>Builds a full address for use in an email.</summary>
    public static string AbsolutePageUrl(this PageModel page, string pageName, object? values = null) =>
        page.Url.Page(pageName, pageHandler: null, values, page.Request.Scheme)
        ?? throw new InvalidOperationException($"No address could be built for the page '{pageName}'.");

    public static async Task<IReadOnlyList<AuthenticationScheme>> GetExternalProvidersAsync(
        this SignInManager<ApplicationUser> signInManager) =>
        (await signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

    /// <summary>
    ///     Keeps the current browser signed in after a change that rotates the user's security stamp. Every
    ///     other session is signed out.
    /// </summary>
    public static async Task RefreshCurrentSessionAsync(
        this SignInManager<ApplicationUser> signInManager,
        ISecurityStampCacheInvalidator stampCache,
        ApplicationUser user,
        CancellationToken cancellationToken)
    {
        await stampCache.InvalidateUserAsync(user.Id, cancellationToken);
        await signInManager.RefreshSignInAsync(user);
    }

    /// <summary>Identity tokens contain characters that email programs and browsers can alter in a link.</summary>
    public static string EncodeToken(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    /// <returns>The token, or an empty string that Identity then rejects as invalid.</returns>
    public static string DecodeToken(string? encoded)
    {
        try
        {
            return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(encoded ?? string.Empty));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Throws when an Identity change that has no user input to correct did not succeed.</summary>
    public static void EnsureSucceeded(this IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(
                "The account change failed: " + Describe(result.Errors));
    }

    /// <summary>Joins the messages, because a page shows only the first error for each input.</summary>
    public static string Describe(IEnumerable<IdentityError> errors) =>
        string.Join(" ", errors.Select(error => error.Description));
}
