using IdentityServerProject.Services.Users;

namespace IdentityServerProject.Services.Diagnostics;

public sealed class StoreHealthStatus
{
    public required string Name { get; set; }
    public bool IsHealthy { get; set; }
    public string? Detail { get; set; }
}

public sealed class SigningKeySummary
{
    public required string KeyId { get; set; }
    public required string Algorithm { get; set; }
    public bool IsX509Certificate { get; set; }
}

/// <summary>
///     A stored user claim whose type the admin claim editor refuses to create. Such a claim is
///     copied onto the signed-in principal verbatim, so a role-typed one grants privilege that no
///     role-based check — including the Last-Admin Guard — can see.
/// </summary>
public sealed class ReservedClaimHolder
{
    public required UserId UserId { get; set; }
    public required string UserName { get; set; }
    public required string ClaimType { get; set; }
    public required string ClaimValue { get; set; }
}

public sealed class DiagnosticsModel
{
    public List<StoreHealthStatus> StoreHealth { get; set; } = new();
    public string? SigningKeyId { get; set; }
    public string? SigningAlgorithm { get; set; }
    public List<SigningKeySummary> ActiveValidationKeys { get; set; } = new();

    /// <summary>
    ///     Users holding a reserved-type user claim (bounded to the requested limit). Empty is the expected state.
    /// </summary>
    public List<ReservedClaimHolder> ReservedClaimHolders { get; set; } = new();

    /// <summary>
    ///     Total number of stored reserved-type user claims across all users, even when
    ///     <see cref="ReservedClaimHolders" /> is truncated or omitted for summary views.
    /// </summary>
    public int TotalReservedClaimHolders { get; set; }

    /// <summary>
    ///     True when <see cref="TotalReservedClaimHolders" /> exceeds the number of rows returned
    ///     in <see cref="ReservedClaimHolders" />.
    /// </summary>
    public bool ReservedClaimHoldersTruncated => TotalReservedClaimHolders > ReservedClaimHolders.Count;
}

/// <summary>
///     Reads read-only diagnostics: connectivity health of the Identity/Configuration/Operational
///     stores, the currently active IdentityServer signing credential material, and any user claims
///     of a reserved (framework-owned) type.
/// </summary>
public interface IDiagnosticsService
{
    Task<DiagnosticsModel> GetDiagnosticsAsync(CancellationToken cancellationToken = default);

    Task<DiagnosticsModel> GetDiagnosticsAsync(
        int maxReservedClaimHolders,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Loads store health, active signing credential status, and the total reserved-claim count
    ///     without fetching individual holder rows.
    /// </summary>
    Task<DiagnosticsModel> GetDashboardDiagnosticsAsync(CancellationToken cancellationToken = default);
}