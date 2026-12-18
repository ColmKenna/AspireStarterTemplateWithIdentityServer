namespace IdentityServerProject.Services.Caching;

/// <summary>
///     No-op implementation used only when an admin service is constructed directly without a
///     host DI container.
/// </summary>
public sealed class NoOpConfigurationStoreCacheInvalidator : IConfigurationStoreCacheInvalidator
{
    public static NoOpConfigurationStoreCacheInvalidator Instance { get; } = new();

    private NoOpConfigurationStoreCacheInvalidator()
    {
    }

    public Task InvalidateClientAsync(string clientId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateCorsOriginsAsync(IEnumerable<string> origins, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateResourcesAsync(CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
