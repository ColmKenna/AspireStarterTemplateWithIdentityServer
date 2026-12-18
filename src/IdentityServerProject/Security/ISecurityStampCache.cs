namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned cache for user security stamps read during cookie authentication validation.
/// </summary>
public interface ISecurityStampCache
{
    /// <summary>
    ///     Returns the cached security stamp for <paramref name="userId" /> when present and unexpired,
    ///     or invokes <paramref name="fetchAsync" /> to load it from the backing store and caches
    ///     non-empty results for the configured TTL.
    /// </summary>
    ValueTask<string?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken = default);
}
