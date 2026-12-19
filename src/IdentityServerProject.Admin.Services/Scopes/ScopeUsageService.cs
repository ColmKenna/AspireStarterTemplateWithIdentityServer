using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Scopes;

public sealed class ScopeUsageService(ConfigurationDbContext configurationDbContext) : IScopeUsageService
{
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public async Task<ScopeUsageCounts> GetClientReferenceCountsAsync(ScopeSet scopeNames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scopeNames);

        IReadOnlyList<string> names = scopeNames.ToValues();
        if (names.Count == 0)
            return new ScopeUsageCounts(Array.Empty<KeyValuePair<ScopeName, int>>());

        Dictionary<string, int> counts = await _configurationDbContext.Set<ClientScope>()
            .AsNoTracking()
            .Where(cs => names.Contains(cs.Scope))
            .GroupBy(cs => cs.Scope)
            .Select(g => new { Scope = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Scope, x => x.Count, cancellationToken);

        return new ScopeUsageCounts(names.Select(name =>
            new KeyValuePair<ScopeName, int>(ScopeName.Create(name), counts.GetValueOrDefault(name, 0))));
    }
}