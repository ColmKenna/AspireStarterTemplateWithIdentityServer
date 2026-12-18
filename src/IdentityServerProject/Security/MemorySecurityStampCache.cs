using IdentityServerProject.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Security;

/// <summary>
///     Host-owned <see cref="IMemoryCache" />-backed security stamp cache and invalidator.
///     Caches non-empty security stamps for the short TTL configured in
///     <see cref="IdentityServerCachingOptions.SecurityStampExpirationSeconds" /> and supports
///     immediate post-commit eviction on admin writes.
/// </summary>
public sealed class MemorySecurityStampCache : ISecurityStampCache, ISecurityStampCacheInvalidator
{
    private const string CacheKeyPrefix = "SecurityStamp:";

    private readonly IMemoryCache _memoryCache;
    private readonly IdentityServerCachingOptions _cachingOptions;
    private readonly TimeProvider _timeProvider;

    public MemorySecurityStampCache(
        IMemoryCache memoryCache,
        IOptions<IdentityServerCachingOptions> cachingOptions,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(memoryCache);
        ArgumentNullException.ThrowIfNull(cachingOptions);

        _memoryCache = memoryCache;
        _cachingOptions = cachingOptions.Value;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async ValueTask<string?> GetOrFetchAsync(
        string userId,
        Func<CancellationToken, Task<string?>> fetchAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fetchAsync);

        if (string.IsNullOrEmpty(userId))
            return null;

        string key = CacheKey(userId);
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (_memoryCache.TryGetValue(key, out CachedSecurityStamp? cached)
            && cached is not null
            && cached.ExpiresAtUtc > now
            && !string.IsNullOrEmpty(cached.SecurityStamp))
        {
            return cached.SecurityStamp;
        }

        string? stamp = await fetchAsync(cancellationToken);

        if (string.IsNullOrEmpty(stamp))
        {
            // Never cache missing/deleted users or null stamps as valid.
            _memoryCache.Remove(key);
            return stamp;
        }

        TimeSpan ttl = TimeSpan.FromSeconds(_cachingOptions.SecurityStampExpirationSeconds);
        if (ttl > TimeSpan.Zero)
        {
            DateTimeOffset expiresAtUtc = _timeProvider.GetUtcNow().Add(ttl);
            _memoryCache.Set(
                key,
                new CachedSecurityStamp(stamp, expiresAtUtc),
                new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl });
        }

        return stamp;
    }

    public Task InvalidateUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(userId))
            return Task.CompletedTask;

        _memoryCache.Remove(CacheKey(userId));
        return Task.CompletedTask;
    }

    internal static string CacheKey(string userId) => $"{CacheKeyPrefix}{userId}";

    private sealed record CachedSecurityStamp(string SecurityStamp, DateTimeOffset ExpiresAtUtc);
}
