namespace IdentityServerProject.Services.Diagnostics;

/// <summary>
///     A bounded page of reserved-claim holders together with the total number of matching claims.
/// </summary>
public sealed record ClaimHoldersPage(
    IReadOnlyList<ReservedClaimHolder> Holders,
    int TotalCount);

/// <summary>
///     Host-owned read access to Identity-store connectivity and user-claim diagnostics.
/// </summary>
public interface IIdentityDiagnosticsStore
{
    public const int DefaultMaxClaimHolders = 100;

    Task<bool> CanConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     The distinct set of user claim types currently stored, so the reserved-type
    ///     policy can be evaluated in memory without needing provider-specific case-insensitive
    ///     or prefix matching pushed down to SQL.
    /// </summary>
    Task<IReadOnlyList<string>> GetDistinctUserClaimTypesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    ///     Counts stored user claims whose type is in <paramref name="claimTypes" /> without
    ///     materializing holder rows.
    /// </summary>
    Task<int> CountClaimHoldersAsync(
        IReadOnlyCollection<string> claimTypes,
        CancellationToken cancellationToken = default);

    /// <summary>
    ///     Up to <paramref name="maxRows" /> users holding a claim of one of the given
    ///     (already reserved-filtered) types, along with the total matching count.
    /// </summary>
    Task<ClaimHoldersPage> GetClaimHoldersAsync(
        IReadOnlyCollection<string> claimTypes,
        int maxRows = DefaultMaxClaimHolders,
        CancellationToken cancellationToken = default);
}