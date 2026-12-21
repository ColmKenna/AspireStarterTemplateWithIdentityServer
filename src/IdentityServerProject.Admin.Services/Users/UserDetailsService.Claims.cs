using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<ClaimChangeResult> AddClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            userId.Value,
            userId.Value,
            () => AddClaimCoreAsync(userId, claim.Type ?? string.Empty, claim.Value ?? string.Empty, cancellationToken),
            cancellationToken);

    private async Task<ClaimChangeResult> AddClaimCoreAsync(UserId userId, string claimType, string claimValue,
        CancellationToken cancellationToken)
    {
        string type = ReservedClaimTypePolicy.Normalize(claimType);
        if (type.Length == 0)
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                "Claim type is required.", ClaimChangeResult.Failed("Claim type is required."), cancellationToken);

        if (type.Length > ValidationConstants.MaxClaimTypeLength)
        {
            string message = $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.";
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(claimValue))
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                "Claim value is required.", ClaimChangeResult.Failed("Claim value is required."), cancellationToken);

        if (claimValue.Length > ValidationConstants.MaxClaimValueLength)
        {
            string message = $"Claim value cannot exceed {ValidationConstants.MaxClaimValueLength} characters.";
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        // Reserved-Claim Guard. A stored claim of a framework-owned type is copied onto the
        // signed-in principal verbatim, so allowing free-text types here would let an
        // administrator mint a role grant that no role-based check can see. See
        // ReservedClaimTypePolicy for the full reasoning.
        if (_reservedClaimTypes.IsReserved(type))
        {
            string message =
                $"'{type}' is a reserved claim type and cannot be assigned here. Roles are granted on the Roles tab; " +
                "identity and security claims are issued by the framework.";
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, AuditReasonCode.ReservedClaimType, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        ClaimMutationOutcome outcome = await _store.AddClaimAsync(userId,
            new UserClaim(type, claimValue ?? string.Empty), cancellationToken);
        switch (outcome.Status)
        {
            case ClaimMutationStatus.AlreadyExists:
                {
                    const string message = "This exact claim is already assigned to the user.";
                    await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId,
                        outcome.TargetName,
                        message, cancellationToken);
                    return ClaimChangeResult.Failed(message);
                }

            case ClaimMutationStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return ClaimChangeResult.Failed("User not found.");

            case ClaimMutationStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return ClaimChangeResult.Failed(outcome.ErrorMessage!);
        }

        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.User, AuditAction.AddClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            userId, outcome.TargetName,
            Details: $"Added claim type '{type}'"), cancellationToken);

        return ClaimChangeResult.Succeeded();
    }

    public Task<ClaimChangeResult> RemoveClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            userId.Value,
            userId.Value,
            () => RemoveClaimCoreAsync(userId, claim.Type ?? string.Empty, claim.Value ?? string.Empty,
                cancellationToken),
            cancellationToken);

    private async Task<ClaimChangeResult> RemoveClaimCoreAsync(UserId userId, string claimType, string claimValue,
        CancellationToken cancellationToken)
    {
        string type = ReservedClaimTypePolicy.Normalize(claimType);
        if (type.Length == 0)
            return await _audit.AuditDeniedAsync(
                AuditAction.RemoveClaim, AuditReasonCode.ValidationFailed, userId, userId,
                "Claim type is required.", ClaimChangeResult.Failed("Claim type is required."), cancellationToken);

        // Deliberately not gated by the Reserved-Claim Guard: removing a claim only ever
        // de-escalates, and reserved claims written before this policy existed need a way out.
        ClaimMutationOutcome outcome = await _store.RemoveClaimAsync(userId,
            new UserClaim(type, claimValue ?? string.Empty), cancellationToken);
        switch (outcome.Status)
        {
            case ClaimMutationStatus.UserNotFound:
                await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return ClaimChangeResult.Failed("User not found.");

            case ClaimMutationStatus.ValidationFailed:
                await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return ClaimChangeResult.Failed(outcome.ErrorMessage!);
        }

        await _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.User, AuditAction.RemoveClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            userId, outcome.TargetName,
            Details: $"Removed claim type '{type}'"), cancellationToken);

        return ClaimChangeResult.Succeeded();
    }
}