using System.Security.Claims;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Security;

/// <summary>
///     Validates the Identity security stamp on authenticated cookie requests using a short-lived
///     in-memory cache backed by a single no-tracking scalar query, instead of rebuilding the full
///     <see cref="ClaimsPrincipal" /> and re-encrypting the cookie on every request.
/// </summary>
public sealed class ScalarSecurityStampValidator : ISecurityStampValidator
{
    private readonly ApplicationDbContext _dbContext;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly IdentityOptions _identityOptions;
    private readonly SecurityStampValidatorOptions _validatorOptions;
    private readonly ISecurityStampCache _securityStampCache;
    private readonly TimeProvider _timeProvider;

    public ScalarSecurityStampValidator(
        ApplicationDbContext dbContext,
        SignInManager<ApplicationUser> signInManager,
        IOptions<IdentityOptions> identityOptions,
        IOptions<SecurityStampValidatorOptions> validatorOptions,
        ISecurityStampCache securityStampCache,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(signInManager);
        ArgumentNullException.ThrowIfNull(identityOptions);
        ArgumentNullException.ThrowIfNull(validatorOptions);
        ArgumentNullException.ThrowIfNull(securityStampCache);

        _dbContext = dbContext;
        _signInManager = signInManager;
        _identityOptions = identityOptions.Value;
        _validatorOptions = validatorOptions.Value;
        _securityStampCache = securityStampCache;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        TimeSpan validationInterval = _validatorOptions.ValidationInterval;
        if (validationInterval > TimeSpan.Zero)
        {
            DateTimeOffset? issuedUtc = context.Properties.IssuedUtc;
            if (issuedUtc.HasValue && _timeProvider.GetUtcNow() - issuedUtc.Value <= validationInterval)
            {
                return;
            }
        }

        ClaimsPrincipal? principal = context.Principal;
        if (principal is null)
        {
            await RejectAsync(context);
            return;
        }

        string? userId = principal.FindFirstValue(_identityOptions.ClaimsIdentity.UserIdClaimType);
        string? cookieStamp = principal.FindFirstValue(_identityOptions.ClaimsIdentity.SecurityStampClaimType);

        if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(cookieStamp))
        {
            await RejectAsync(context);
            return;
        }

        string? storedStamp = await _securityStampCache.GetOrFetchAsync(
            userId,
            ct => _dbContext.Users
                .AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.SecurityStamp)
                .FirstOrDefaultAsync(ct),
            context.HttpContext.RequestAborted);

        if (string.IsNullOrEmpty(storedStamp) || !string.Equals(storedStamp, cookieStamp, StringComparison.Ordinal))
        {
            await RejectAsync(context);
            return;
        }

        // Stamp matches: leave context.Principal unchanged and do not set context.ShouldRenew = true.
        // CookieAuthenticationHandler continues to enforce SlidingExpiration on its normal window.
    }

    private async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await _signInManager.SignOutAsync();
    }
}
