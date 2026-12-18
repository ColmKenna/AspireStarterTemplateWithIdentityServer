namespace IdentityServerProject.Security;

/// <summary>
///     No-op <see cref="ISecurityStampCacheInvalidator" /> used when cache invalidation is not
///     configured (for example, in isolated adapter unit tests).
/// </summary>
public sealed class NoOpSecurityStampCacheInvalidator : ISecurityStampCacheInvalidator
{
    public static NoOpSecurityStampCacheInvalidator Instance { get; } = new();

    private NoOpSecurityStampCacheInvalidator()
    {
    }

    public Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
