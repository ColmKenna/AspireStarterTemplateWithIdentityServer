using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using QRCoder;

namespace IdentityServerProject.Pages.Account.Manage;

public sealed class EnableAuthenticatorModel(
    SignInManager<ApplicationUser> signInManager,
    ISecurityStampCacheInvalidator stampCache,
    IOptions<AccountOptions> options) : PageModel
{
    internal const int RecoveryCodeCount = 10;

    private readonly UserManager<ApplicationUser> _userManager = signInManager.UserManager;

    [BindProperty]
    [Required(ErrorMessage = "Enter the code.")]
    [StringLength(16)]
    public string Code { get; set; } = string.Empty;

    public string SharedKey { get; private set; } = string.Empty;
    public string QrCodeDataUri { get; private set; } = string.Empty;
    public IReadOnlyList<string> RecoveryCodes { get; private set; } = [];

    public Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        WhenTwoFactorIsOffAsync(_ => Task.CompletedTask, cancellationToken);

    public Task<IActionResult> OnPostAsync(CancellationToken cancellationToken) =>
        WhenTwoFactorIsOffAsync(async user =>
        {
            if (!ModelState.IsValid)
                return;

            if (!TwoFactorCode.TryParseAuthenticatorCode(Code, out string code) ||
                !await _userManager.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, code))
            {
                ModelState.AddModelError(nameof(Code), "That code did not work. Check it and try again.");
                return;
            }

            // Codes first. If the second step fails, two-factor stays off and nobody is locked out.
            IEnumerable<string>? codes = await _userManager.GenerateNewTwoFactorRecoveryCodesAsync(user, RecoveryCodeCount);
            (await _userManager.SetTwoFactorEnabledAsync(user, true)).EnsureSucceeded();
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            RecoveryCodes = [.. codes!];
        }, cancellationToken);

    private async Task<IActionResult> WhenTwoFactorIsOffAsync(
        Func<ApplicationUser, Task> action,
        CancellationToken cancellationToken)
    {
        ApplicationUser? user = await _userManager.GetUserAsync(User);
        if (user is null)
            return Challenge();
        if (user.TwoFactorEnabled)
            return RedirectToPage("./Index");

        await LoadKeyAsync(user, cancellationToken);
        await action(user);
        return Page();
    }

    private async Task LoadKeyAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        string? key = await _userManager.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            (await _userManager.ResetAuthenticatorKeyAsync(user)).EnsureSucceeded();
            await signInManager.RefreshCurrentSessionAsync(stampCache, user, cancellationToken);
            key = await _userManager.GetAuthenticatorKeyAsync(user);
        }

        SharedKey = string.Join(' ', key!.Chunk(4).Select(group => new string(group))).ToLowerInvariant();

        string issuer = Uri.EscapeDataString(options.Value.ApplicationName);
        string account = Uri.EscapeDataString(user.UserName ?? user.Id);
        using var generator = new QRCodeGenerator();
        using QRCodeData qrCode = generator.CreateQrCode(
            $"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6", QRCodeGenerator.ECCLevel.M);
        using var image = new PngByteQRCode(qrCode);
        QrCodeDataUri = "data:image/png;base64," + Convert.ToBase64String(image.GetGraphic(5));
    }
}
