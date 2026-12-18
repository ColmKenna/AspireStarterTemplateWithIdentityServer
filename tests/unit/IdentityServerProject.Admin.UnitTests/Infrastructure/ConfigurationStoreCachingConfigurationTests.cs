using System.Text.Json;
using Duende.IdentityServer.Configuration;
using Duende.IdentityServer.EntityFramework.Services;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Stores;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data.Adapters;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Configuration;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public class ConfigurationStoreCachingConfigurationTests
{
    [Fact]
    public void ShippedAppsettingsJson_DeclaresTheSameValuesAsTheCodeAndDuendeDefaults()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));

        JsonElement caching = document.RootElement
            .GetProperty("IdentityServer")
            .GetProperty("Caching");

        var duendeDefaults = new CachingOptions();

        Assert.Equal(
            IdentityServerCachingOptions.DefaultClientStoreExpirationSeconds,
            caching.GetProperty("ClientStoreExpirationSeconds").GetInt32());
        Assert.Equal(
            IdentityServerCachingOptions.DefaultResourceStoreExpirationSeconds,
            caching.GetProperty("ResourceStoreExpirationSeconds").GetInt32());
        Assert.Equal(
            IdentityServerCachingOptions.DefaultCorsExpirationSeconds,
            caching.GetProperty("CorsExpirationSeconds").GetInt32());

        Assert.Equal(
            duendeDefaults.ClientStoreExpiration,
            TimeSpan.FromSeconds(IdentityServerCachingOptions.DefaultClientStoreExpirationSeconds));
        Assert.Equal(
            duendeDefaults.ResourceStoreExpiration,
            TimeSpan.FromSeconds(IdentityServerCachingOptions.DefaultResourceStoreExpirationSeconds));
        Assert.Equal(
            duendeDefaults.CorsExpiration,
            TimeSpan.FromSeconds(IdentityServerCachingOptions.DefaultCorsExpirationSeconds));
    }

    [Fact]
    public void ConfiguredSection_OverridesTheCodeDefaults()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["IdentityServer:Caching:ClientStoreExpirationSeconds"] = "120",
                ["IdentityServer:Caching:ResourceStoreExpirationSeconds"] = "240",
                ["IdentityServer:Caching:CorsExpirationSeconds"] = "360"
            })
            .Build();

        IdentityServerCachingOptions options = configuration
            .GetSection(IdentityServerCachingOptions.SectionName)
            .Get<IdentityServerCachingOptions>() ?? new IdentityServerCachingOptions();

        Assert.Equal(120, options.ClientStoreExpirationSeconds);
        Assert.Equal(240, options.ResourceStoreExpirationSeconds);
        Assert.Equal(360, options.CorsExpirationSeconds);
        Assert.True(options.IsValid);
    }

    [Fact]
    public void AbsentSection_FallsBackToTheCodeDefaults()
    {
        IConfiguration configuration = new ConfigurationBuilder().Build();

        IdentityServerCachingOptions options = configuration
            .GetSection(IdentityServerCachingOptions.SectionName)
            .Get<IdentityServerCachingOptions>() ?? new IdentityServerCachingOptions();

        Assert.Equal(IdentityServerCachingOptions.DefaultClientStoreExpirationSeconds, options.ClientStoreExpirationSeconds);
        Assert.Equal(IdentityServerCachingOptions.DefaultResourceStoreExpirationSeconds, options.ResourceStoreExpirationSeconds);
        Assert.Equal(IdentityServerCachingOptions.DefaultCorsExpirationSeconds, options.CorsExpirationSeconds);
        Assert.True(options.IsValid);
    }

    [Theory]
    [InlineData(0, 900, 900)]
    [InlineData(-1, 900, 900)]
    [InlineData(900, 0, 900)]
    [InlineData(900, 900, 0)]
    public void NonPositiveExpirations_FailValidation(int clientSeconds, int resourceSeconds, int corsSeconds)
    {
        var options = new IdentityServerCachingOptions
        {
            ClientStoreExpirationSeconds = clientSeconds,
            ResourceStoreExpirationSeconds = resourceSeconds,
            CorsExpirationSeconds = corsSeconds
        };

        Assert.False(options.IsValid);
    }

    [Fact]
    public async Task DuendeConfigurationStoreCacheInvalidator_EvictsExactDuendeHybridCacheKeys()
    {
        var spyCache = new RecordingHybridCache();
        var invalidator = new DuendeConfigurationStoreCacheInvalidator(spyCache);

        await invalidator.InvalidateClientAsync("  client-alpha  ");
        await invalidator.InvalidateCorsOriginsAsync(["https://SPA.Example.Test", "https://spa.example.test", "   "]);
        await invalidator.InvalidateResourcesAsync();

        string expectedClientKey = $"IS:{typeof(Client).FullName}-client-alpha";
        string corsEntryTypeName = typeof(CachingCorsPolicyService<CorsPolicyService>.CorsCacheEntry).FullName!;
        string expectedCorsKeyOriginal = $"IS:{corsEntryTypeName}-https://SPA.Example.Test";
        string expectedCorsKeyLower = $"IS:{corsEntryTypeName}-https://spa.example.test";
        string expectedResourcesKey = $"IS:{typeof(Resources).FullName}-__all__";

        Assert.Contains(expectedClientKey, spyCache.RemovedKeys);
        Assert.Contains(expectedCorsKeyOriginal, spyCache.RemovedKeys);
        Assert.Contains(expectedCorsKeyLower, spyCache.RemovedKeys);
        Assert.Contains(expectedResourcesKey, spyCache.RemovedKeys);
        Assert.Equal(4, spyCache.RemovedKeys.Count);
    }

    private sealed class RecordingHybridCache : HybridCache
    {
        public List<string> RemovedKeys { get; } = [];

        public override ValueTask<T> GetOrCreateAsync<TState, T>(
            string key,
            TState state,
            Func<TState, CancellationToken, ValueTask<T>> factory,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default) =>
            factory(state, cancellationToken);

        public override ValueTask SetAsync<T>(
            string key,
            T value,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
        {
            RemovedKeys.Add(key);
            return ValueTask.CompletedTask;
        }

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
