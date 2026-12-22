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
        if (ValidateAddClaimInput(type, claimValue) is (AuditReasonCode reasonCode, string validationMessage))
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, reasonCode, userId, userId,
                validationMessage, ClaimChangeResult.Failed(validationMessage), cancellationToken);

        ClaimMutationOutcome outcome = await _store.AddClaimAsync(userId,
            new UserClaim(type, claimValue), cancellationToken);
        if (MapAddClaimDenial(outcome) is (AuditReasonCode denialReason, string denialMessage))
            return await _audit.AuditDeniedAsync(
                AuditAction.AddClaim, denialReason, userId, outcome.TargetName,
                denialMessage, ClaimChangeResult.Failed(denialMessage), cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.AddClaim, userId, outcome.TargetName,
            $"Added claim type '{type}'", cancellationToken);

        return ClaimChangeResult.Succeeded();
    }

    private (AuditReasonCode ReasonCode, string Message)? ValidateAddClaimInput(string type, string claimValue)
    {
        if (type.Length == 0)
            return (AuditReasonCode.ValidationFailed, "Claim type is required.");

        if (type.Length > ValidationConstants.MaxClaimTypeLength)
            return (AuditReasonCode.ValidationFailed,
                $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.");

        if (string.IsNullOrWhiteSpace(claimValue))
            return (AuditReasonCode.ValidationFailed, "Claim value is required.");

        if (claimValue.Length > ValidationConstants.MaxClaimValueLength)
            return (AuditReasonCode.ValidationFailed,
                $"Claim value cannot exceed {ValidationConstants.MaxClaimValueLength} characters.");

        // Reserved-Claim Guard. A stored claim of a framework-owned type is copied onto the
        // signed-in principal verbatim, so allowing free-text types here would let an
        // administrator mint a role grant that no role-based check can see. See
        // ReservedClaimTypePolicy for the full reasoning.
        if (_reservedClaimTypes.IsReserved(type))
            return (AuditReasonCode.ReservedClaimType,
                $"'{type}' is a reserved claim type and cannot be assigned here. Roles are granted on the Roles tab; " +
                "identity and security claims are issued by the framework.");

        return null;
    }

    private static (AuditReasonCode ReasonCode, string Message)? MapAddClaimDenial(ClaimMutationOutcome outcome) =>
        outcome.Status switch
        {
            ClaimMutationStatus.AlreadyExists => (AuditReasonCode.ValidationFailed,
                "This exact claim is already assigned to the user."),
            ClaimMutationStatus.UserNotFound => (AuditReasonCode.NotFound, "User not found."),
            // The caller's pattern match treats a null message as "not denied".
            ClaimMutationStatus.ValidationFailed => (AuditReasonCode.ValidationFailed,
                outcome.ErrorMessage ?? "Validation failed."),
            _ => null
        };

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

        await _audit.AuditSucceededAsync(
            AuditAction.RemoveClaim, userId, outcome.TargetName,
            $"Removed claim type '{type}'", cancellationToken);

        return ClaimChangeResult.Succeeded();
    }
}