namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned invalidator for evicting cached user security stamps immediately after an
///     admin mutation commits.
/// </summary>
public interface ISecurityStampCacheInvalidator
{
    /// <summary>
    ///     Evicts the cached security stamp entry for <paramref name="userId" />.
    /// </summary>
    Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default);
}
