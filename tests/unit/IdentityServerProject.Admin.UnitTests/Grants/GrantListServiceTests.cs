using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Users;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Grants;

public sealed class GrantListServiceTests : IDisposable
{
    private static readonly DateTime FixedUtcNow = new(2026, 7, 21, 12, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _grantConnection;
    private readonly PersistedGrantDbContext _grantDbContext;
    private readonly SqliteConnection _configConnection;
    private readonly ConfigurationDbContext _configDbContext;
    private readonly GrantListService _sut;

    public GrantListServiceTests()
    {
        _grantConnection = new SqliteConnection("DataSource=:memory:");
        _grantConnection.Open();
        DbContextOptions<PersistedGrantDbContext> grantOptions = new DbContextOptionsBuilder<PersistedGrantDbContext>()
            .UseSqlite(_grantConnection)
            .Options;
        _grantDbContext = new PersistedGrantDbContext(grantOptions)
        {
            StoreOptions = new OperationalStoreOptions()
        };
        _grantDbContext.Database.EnsureCreated();

        _configConnection = new SqliteConnection("DataSource=:memory:");
        _configConnection.Open();
        DbContextOptions<ConfigurationDbContext> configOptions = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_configConnection)
            .Options;
        _configDbContext = new ConfigurationDbContext(configOptions)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
        _configDbContext.Database.EnsureCreated();

        _sut = new GrantListService(
            _grantDbContext,
            _configDbContext,
            Mock.Of<IAuditWriter>(),
            new FixedTimeProvider(FixedUtcNow));
    }

    public void Dispose()
    {
        _grantDbContext.Dispose();
        _grantConnection.Dispose();
        _configDbContext.Dispose();
        _configConnection.Dispose();
    }

    [Fact]
    public async Task Should_ApplyMultiFieldPrefixFiltersAndProjectClientNamesAndExpiration_When_GetGrantsAsync()
    {
        _configDbContext.Clients.AddRange(
            new Client { ClientId = "web-app-1", ClientName = "Web Portal" },
            new Client { ClientId = "web-app-2", ClientName = "   " });
        await _configDbContext.SaveChangesAsync();

        _grantDbContext.PersistedGrants.AddRange(
            new PersistedGrant
            {
                Key = "k-1",
                Type = "refresh_token",
                SubjectId = "sub-alice-1",
                SessionId = "sess-1",
                ClientId = "web-app-1",
                Description = "Active refresh",
                CreationTime = FixedUtcNow.AddMinutes(-10),
                Expiration = FixedUtcNow.AddHours(2),
                Data = "{}"
            },
            new PersistedGrant
            {
                Key = "k-2",
                Type = "refresh_token",
                SubjectId = "sub-alice-2",
                SessionId = "sess-2",
                ClientId = "web-app-2",
                Description = "Expired refresh",
                CreationTime = FixedUtcNow.AddMinutes(-5),
                Expiration = FixedUtcNow.AddMinutes(-1),
                Data = "{}"
            },
            new PersistedGrant
            {
                Key = "k-3",
                Type = "reference_token",
                SubjectId = "sub-alice-3",
                ClientId = "web-app-1",
                CreationTime = FixedUtcNow.AddMinutes(-2),
                Expiration = null,
                Data = "{}"
            },
            new PersistedGrant
            {
                Key = "k-4",
                Type = "refresh_token",
                SubjectId = "sub-bob-1",
                ClientId = "web-app-1",
                CreationTime = FixedUtcNow.AddMinutes(-1),
                Expiration = FixedUtcNow.AddDays(1),
                Data = "{}"
            });
        await _grantDbContext.SaveChangesAsync();

        var filter = new GrantFilter
        {
            SubjectId = UserId.Create("sub-alice"),
            ClientId = ClientId.Create("web-app"),
            TypeFilter = "refresh"
        };

        ListResult<GrantListItem> result = await _sut.GetGrantsAsync(filter, new Pagination(1, 10, 0));

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(2, result.Items.Count);

        // Ordered by CreationTime descending: k-2 (-5 min) before k-1 (-10 min)
        GrantListItem first = result.Items[0];
        Assert.Equal("k-2", first.Key.Value);
        Assert.Equal("web-app-2", first.ClientName); // Blank ClientName falls back to ClientId
        Assert.True(first.IsExpired);
        Assert.Equal("Expired", first.ExpirationFormatted);

        GrantListItem second = result.Items[1];
        Assert.Equal("k-1", second.Key.Value);
        Assert.Equal("Web Portal", second.ClientName);
        Assert.False(second.IsExpired);
        Assert.Equal("in 2 hours", second.ExpirationFormatted);
    }

    [Fact]
    public async Task Should_ReturnEmptyResultWithoutClientLookupFailure_When_NoGrantsMatch()
    {
        ListResult<GrantListItem> result = await _sut.GetGrantsAsync(
            new GrantFilter { SubjectId = UserId.Create("nonexistent") },
            new Pagination(1, 10, 0));

        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Items);
        Assert.Equal(1, result.PageNumber);
        Assert.Equal(10, result.PageSize);
    }

    [Fact]
    public async Task Should_FallbackToClientIdAndFormatNeverExpiration_When_ClientMissingFromConfigStore()
    {
        _grantDbContext.PersistedGrants.Add(new PersistedGrant
        {
            Key = "k-missing-client",
            Type = "user_consent",
            SubjectId = null,
            ClientId = "unregistered-client",
            CreationTime = FixedUtcNow,
            Expiration = null,
            Data = "{}"
        });
        await _grantDbContext.SaveChangesAsync();

        ListResult<GrantListItem> result = await _sut.GetGrantsAsync();

        GrantListItem item = Assert.Single(result.Items);
        Assert.Null(item.SubjectId);
        Assert.Equal("unregistered-client", item.ClientName);
        Assert.False(item.IsExpired);
        Assert.Equal("Never", item.ExpirationFormatted);
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        private readonly DateTimeOffset _utcNow = new(utcNow, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _utcNow;
    }
}
