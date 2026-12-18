namespace IdentityServerProject.Services.Caching;

/// <summary>
///     Host-owned port for evicting cached IdentityServer configuration store entries after an
///     admin mutation commits. Keeping this port in the services library prevents admin services
///     from depending on host startup or concrete cache storage types.
/// </summary>
public interface IConfigurationStoreCacheInvalidator
{
    /// <summary>
    ///     Evicts the cached client entry for the given <paramref name="clientId" />.
    /// </summary>
    Task InvalidateClientAsync(string clientId, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Evicts cached CORS policy decisions for the given <paramref name="origins" />.
    /// </summary>
    Task InvalidateCorsOriginsAsync(IEnumerable<string> origins, CancellationToken cancellationToken = default);

    /// <summary>
    ///     Evicts the cached IdentityServer resources snapshot (API resources, API scopes, and
    ///     identity resources).
    /// </summary>
    Task InvalidateResourcesAsync(CancellationToken cancellationToken = default);
}
