using System.Data;
using System.Security.Claims;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Data.Adapters;

public sealed partial class EfIdentityUserAdministrationStore
{
    public Task<ClaimMutationOutcome> AddClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                () => AddClaimWithStampRotationAsync(user, claimType, claimValue),
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                error => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, error),
                cancellationToken,
                IsolationLevel.Serializable,
                () => FindExistingClaimOutcomeAsync(userIdValue, targetName, claimType, claimValue, cancellationToken),
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    public Task<ClaimMutationOutcome> RemoveClaimAsync(
        UserId userId, UserClaim claim, CancellationToken cancellationToken = default)
    {
        string claimType = claim.Type ?? string.Empty;
        string claimValue = claim.Value ?? string.Empty;
        string userIdValue = userId.Value ?? string.Empty;

        return ExecuteWithUserAsync(
            userIdValue,
            () => new ClaimMutationOutcome(ClaimMutationStatus.UserNotFound, userIdValue, null),
            (user, targetName) => ExecuteIdentityTransactionAsync(
                async () =>
                {
                    IdentityResult result =
                        await _userManager.RemoveClaimAsync(user, new Claim(claimType, claimValue));
                    return result.Succeeded ? await _userManager.UpdateSecurityStampAsync(user) : result;
                },
                () => new ClaimMutationOutcome(ClaimMutationStatus.Applied, targetName, null),
                error => new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, targetName, error),
                cancellationToken,
                onCommitted: () => _securityStampCacheInvalidator.InvalidateUserAsync(user.Id, cancellationToken)),
            cancellationToken);
    }

    private async Task<IdentityResult> AddClaimWithStampRotationAsync(
        ApplicationUser user,
        string claimType,
        string claimValue)
    {
        IdentityResult result = await _userManager.AddClaimAsync(user, new Claim(claimType, claimValue));
        return result.Succeeded ? await _userManager.UpdateSecurityStampAsync(user) : result;
    }

    private async Task<ClaimMutationOutcome?> FindExistingClaimOutcomeAsync(
        string userIdValue,
        string targetName,
        string claimType,
        string claimValue,
        CancellationToken cancellationToken)
    {
        bool alreadyExists = await _dbContext.UserClaims.AnyAsync(
            existingClaim => existingClaim.UserId == userIdValue
                             && existingClaim.ClaimType == claimType
                             && existingClaim.ClaimValue == claimValue,
            cancellationToken);
        return alreadyExists
            ? new ClaimMutationOutcome(ClaimMutationStatus.AlreadyExists, targetName, null)
            : null;
    }
}
