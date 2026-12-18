using Duende.IdentityServer;
using Duende.IdentityServer.EntityFramework.Services;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Stores;
using IdentityServerProject.Services.Caching;
using Microsoft.Extensions.Caching.Hybrid;

namespace IdentityServerProject.Data.Adapters;

/// <summary>
///     Host-owned adapter for <see cref="IConfigurationStoreCacheInvalidator" /> backed by Duende
///     IdentityServer's keyed <see cref="HybridCache" /> configuration store cache.
/// </summary>
public sealed class DuendeConfigurationStoreCacheInvalidator(
    [FromKeyedServices(ServiceProviderKeys.ConfigurationStoreCache)] HybridCache cache)
    : IConfigurationStoreCacheInvalidator
{
    private const string CacheKeyPrefix = "IS";
    private const string AllResourcesKey = "__all__";

    private static readonly string ClientKeyPrefix = $"{CacheKeyPrefix}:{typeof(Client).FullName}-";
    private static readonly string ResourcesAllKey = $"{CacheKeyPrefix}:{typeof(Resources).FullName}-{AllResourcesKey}";
    private static readonly string CorsKeyPrefix =
        $"{CacheKeyPrefix}:{typeof(CachingCorsPolicyService<CorsPolicyService>.CorsCacheEntry).FullName}-";

    private readonly HybridCache _cache = cache;

    public async Task InvalidateClientAsync(string clientId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return;

        await _cache.RemoveAsync(ClientCacheKey(clientId.Trim()), cancellationToken);
    }

    public async Task InvalidateCorsOriginsAsync(IEnumerable<string> origins, CancellationToken cancellationToken = default)
    {
        if (origins is null)
            return;

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (string origin in origins)
        {
            if (string.IsNullOrWhiteSpace(origin))
                continue;

            string trimmed = origin.Trim();
            keys.Add(CorsCacheKey(trimmed));

            string lower = trimmed.ToLowerInvariant();
            if (!string.Equals(lower, trimmed, StringComparison.Ordinal))
                keys.Add(CorsCacheKey(lower));
        }

        foreach (string key in keys)
            await _cache.RemoveAsync(key, cancellationToken);
    }

    public async Task InvalidateResourcesAsync(CancellationToken cancellationToken = default)
    {
        await _cache.RemoveAsync(ResourcesCacheKey(), cancellationToken);
    }

    internal static string ClientCacheKey(string clientId) => $"{ClientKeyPrefix}{clientId}";

    internal static string CorsCacheKey(string origin) => $"{CorsKeyPrefix}{origin}";

    internal static string ResourcesCacheKey() => ResourcesAllKey;
}
