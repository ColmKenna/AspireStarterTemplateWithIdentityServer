using System.Data.Common;
using System.Text.RegularExpressions;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Grants;
using IdentityServerProject.Services.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.Grants;

public class GrantListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public GrantListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static PersistedGrant MakeGrant(string key, string clientId, string subjectId, string type = "user_consent",
        DateTime? expiration = null)
    {
        return new PersistedGrant
        {
            Key = key,
            Type = type,
            ClientId = clientId,
            SubjectId = subjectId,
            CreationTime = DateTime.UtcNow.AddHours(-1),
            Expiration = expiration ?? DateTime.UtcNow.AddDays(7),
            Data = "{}"
        };
    }

    private async Task SeedAsync(IEnumerable<PersistedGrant>? grants = null, IEnumerable<Client>? clients = null)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            if (grants != null)
            {
                foreach (PersistedGrant grant in grants) grantDb.PersistedGrants.Add(grant);
                await grantDb.SaveChangesAsync();
            }

            if (clients != null)
            {
                foreach (Client client in clients) configDb.Clients.Add(client);
                await configDb.SaveChangesAsync();
            }
        });
    }

    [Fact]
    public async Task GetGrantsAsync_ReturnsGrants_WithResolvedClientNames()
    {
        string tag = $"grant-test-{Guid.NewGuid():N}";
        string clientId = $"{tag}-client-id";
        string clientName = $"{tag} Client Display Name";

        var client = new Client
        {
            ClientId = clientId,
            ClientName = clientName
        };

        PersistedGrant grant = MakeGrant($"{tag}-key", clientId, $"{tag}-user-1");

        await SeedAsync(new[] { grant }, new[] { client });

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();
            ListResult<GrantListItem> result = await service.GetGrantsAsync(
                new GrantFilter(ClientId: ClientId.Create(clientId)),
                Pagination.From(1, 10));

            GrantListItem item = Assert.Single(result.Items);
            Assert.Equal(clientName, item.ClientName);
            Assert.Equal(clientId, item.ClientId);
        });
    }

    [Fact]
    public async Task GetGrantsAsync_FiltersBySubjectId_ReturnsMatchingGrants()
    {
        string tag = $"grant-subject-{Guid.NewGuid():N}";
        PersistedGrant g1 = MakeGrant($"{tag}-key-1", $"{tag}-client", $"{tag}-target-user");
        PersistedGrant g2 = MakeGrant($"{tag}-key-2", $"{tag}-client", $"{tag}-other-user");

        await SeedAsync(new[] { g1, g2 });

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();
            ListResult<GrantListItem> result = await service.GetGrantsAsync(
                new GrantFilter(UserId.Create($"{tag}-target-user")),
                Pagination.From(1, 10));

            GrantListItem item = Assert.Single(result.Items);
            Assert.Equal(g1.Key, item.Key);
        });
    }

    [Fact]
    public async Task Should_ReturnSameGrantListProjection_When_StoredDataIsLarge()
    {
        var tag = $"grant-projection-{Guid.NewGuid():N}";
        var subjectId = $"{tag}-subject";
        var firstClientId = $"{tag}-client-1";
        var secondClientId = $"{tag}-client-2";
        var now = DateTime.UtcNow;
        var firstExpiration = now.AddDays(2);
        var secondExpiration = now.AddDays(3);

        var first = MakeGrant($"{tag}-key-1", firstClientId, subjectId, "refresh_token", firstExpiration);
        first.CreationTime = now.AddHours(-2);
        first.SessionId = $"{tag}-session-1";
        first.Description = "Older grant";
        first.Data = new string('x', 65_536);

        var second = MakeGrant($"{tag}-key-2", secondClientId, subjectId, "authorization_code", secondExpiration);
        second.CreationTime = now.AddHours(-1);
        second.SessionId = $"{tag}-session-2";
        second.Description = "Newer grant";
        second.Data = new string('y', 65_536);

        await SeedAsync(
            new[] { first, second },
            new[]
            {
                new Client { ClientId = firstClientId, ClientName = "First client" },
                new Client { ClientId = secondClientId, ClientName = "Second client" }
            });

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IGrantListService>();
            var result = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create(subjectId)),
                pagination: Pagination.From(1, 10));

            Assert.Equal(2, result.TotalCount);
            Assert.Equal(1, result.PageNumber);
            Assert.Equal(10, result.PageSize);

            var newer = result.Items[0];
            Assert.Equal(second.Key, newer.Key.Value);
            Assert.Equal(second.Type, newer.Type);
            Assert.Equal(second.SubjectId, newer.SubjectId?.Value);
            Assert.Equal(second.SessionId, newer.SessionId);
            Assert.Equal(second.ClientId, newer.ClientId.Value);
            Assert.Equal("Second client", newer.ClientName);
            Assert.Equal(second.Description, newer.Description);
            Assert.Equal(second.CreationTime, newer.CreationTime);
            Assert.Equal(second.Expiration, newer.Expiration);
            Assert.False(newer.IsExpired);
            Assert.False(string.IsNullOrWhiteSpace(newer.ExpirationFormatted));

            var older = result.Items[1];
            Assert.Equal(first.Key, older.Key.Value);
            Assert.Equal(first.Type, older.Type);
            Assert.Equal(first.SubjectId, older.SubjectId?.Value);
            Assert.Equal(first.SessionId, older.SessionId);
            Assert.Equal(first.ClientId, older.ClientId.Value);
            Assert.Equal("First client", older.ClientName);
            Assert.Equal(first.Description, older.Description);
            Assert.Equal(first.CreationTime, older.CreationTime);
            Assert.Equal(first.Expiration, older.Expiration);
            Assert.False(older.IsExpired);
            Assert.False(string.IsNullOrWhiteSpace(older.ExpirationFormatted));
        });
    }

    [Theory]
    [InlineData(null, "Never")]
    [InlineData(-5, "Expired")]
    [InlineData(120, "in 2 hours")]
    [InlineData(2880, "in 2 days")]
    public void FormatRelativeExpiration_CalculatesCorrectRelativeTimes(int? minutesFromNow, string expectedFormat)
    {
        var now = new DateTime(2026, 7, 21, 12, 0, 0, DateTimeKind.Utc);
        DateTime? expiration = minutesFromNow.HasValue ? now.AddMinutes(minutesFromNow.Value) : null;

        string formatted = GrantListService.FormatRelativeExpiration(expiration, now);

        Assert.Equal(expectedFormat, formatted);
    }

    [Fact]
    public async Task RevokeGrantAsync_ExistingGrant_RemovesGrantFromDatabase()
    {
        string tag = $"grant-revoke-{Guid.NewGuid():N}";
        string grantKey = $"{tag}-key";
        PersistedGrant grant = MakeGrant(grantKey, $"{tag}-client", $"{tag}-user");

        await SeedAsync(new[] { grant });

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();
            RevokeGrantResult result = await service.RevokeGrantAsync(GrantKey.Create(grantKey));

            Assert.Equal(RevokeGrantResult.Revoked, result);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            PersistedGrant? existing = grantDb.PersistedGrants.FirstOrDefault(g => g.Key == grantKey);
            Assert.Null(existing);
        });
    }

    [Fact]
    public async Task RevokeGrantsBySubjectAsync_RemovesAllSubjectGrants()
    {
        string tag = $"grant-revoke-subject-{Guid.NewGuid():N}";
        string subjectId = $"{tag}-user-multi";
        PersistedGrant g1 = MakeGrant($"{tag}-key-1", $"{tag}-client-1", subjectId);
        PersistedGrant g2 = MakeGrant($"{tag}-key-2", $"{tag}-client-2", subjectId);

        await SeedAsync(new[] { g1, g2 });

        _factory.PersistedGrantCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();
            int count = await service.RevokeGrantsBySubjectAsync(UserId.Create(subjectId));

            Assert.Equal(2, count);
        });

        var persistedGrantDeletes = _factory.PersistedGrantCommands.Commands
            .Where(command => command.Contains("DELETE FROM \"PersistedGrants\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(persistedGrantDeletes);
        Assert.Contains("WHERE", persistedGrantDeletes[0], StringComparison.OrdinalIgnoreCase);

        await _factory.RunInScopeAsync(async sp =>
        {
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            var existing = grantDb.PersistedGrants.Where(g => g.SubjectId == subjectId).ToList();
            Assert.Empty(existing);
        });
    }

    [Fact]
    public async Task GetGrantsAsync_WithIdenticalCreationTime_OrdersDeterministicallyByIdDescending()
    {
        string tag = $"grant-tiebreak-{Guid.NewGuid():N}";
        string subjectId = $"{tag}-subject";
        DateTime sharedCreationTime = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

        PersistedGrant first = MakeGrant($"{tag}-key-1", $"{tag}-client", subjectId);
        first.CreationTime = sharedCreationTime;

        PersistedGrant second = MakeGrant($"{tag}-key-2", $"{tag}-client", subjectId);
        second.CreationTime = sharedCreationTime;

        PersistedGrant third = MakeGrant($"{tag}-key-3", $"{tag}-client", subjectId);
        third.CreationTime = sharedCreationTime;

        await SeedAsync(new[] { first, second, third });

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();
            ListResult<GrantListItem> page1 = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create(subjectId)),
                Pagination.From(1, 2));
            ListResult<GrantListItem> page2 = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create(subjectId)),
                Pagination.From(2, 2));

            Assert.Equal(3, page1.TotalCount);
            Assert.Equal(new[] { third.Key, second.Key }, page1.Items.Select(i => i.Key.Value).ToArray());
            Assert.Equal(new[] { first.Key }, page2.Items.Select(i => i.Key.Value).ToArray());
        });
    }

    [Fact]
    public async Task GetGrantsAsync_UsesInjectedTimeProviderForExpirationFormattingAndStatus()
    {
        string tag = $"grant-time-{Guid.NewGuid():N}";
        string subjectId = $"{tag}-subject";
        var start = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(start);

        PersistedGrant expiringGrant = new()
        {
            Key = $"{tag}-expiring",
            Type = "refresh_token",
            ClientId = $"{tag}-client",
            SubjectId = subjectId,
            CreationTime = start.AddHours(-1).UtcDateTime,
            Expiration = start.AddHours(2).UtcDateTime,
            Data = "{}"
        };

        PersistedGrant nonExpiringGrant = new()
        {
            Key = $"{tag}-never",
            Type = "user_consent",
            ClientId = $"{tag}-client",
            SubjectId = subjectId,
            CreationTime = start.AddHours(-2).UtcDateTime,
            Expiration = null,
            Data = "{}"
        };

        await SeedAsync(new[] { expiringGrant, nonExpiringGrant });

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = new GrantListService(
                sp.GetRequiredService<PersistedGrantDbContext>(),
                sp.GetRequiredService<ConfigurationDbContext>(),
                sp.GetRequiredService<IAuditWriter>(),
                fakeTime);

            ListResult<GrantListItem> before = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create(subjectId)),
                Pagination.From(1, 10));

            GrantListItem expiringBefore = before.Items.Single(i => i.Key.Value == expiringGrant.Key);
            GrantListItem neverBefore = before.Items.Single(i => i.Key.Value == nonExpiringGrant.Key);
            Assert.False(expiringBefore.IsExpired);
            Assert.Equal("in 2 hours", expiringBefore.ExpirationFormatted);
            Assert.False(neverBefore.IsExpired);
            Assert.Equal("Never", neverBefore.ExpirationFormatted);

            // Advance to exact expiration boundary
            fakeTime.Advance(TimeSpan.FromHours(2));

            ListResult<GrantListItem> atBoundary = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create(subjectId)),
                Pagination.From(1, 10));

            GrantListItem expiringAtBoundary = atBoundary.Items.Single(i => i.Key.Value == expiringGrant.Key);
            GrantListItem neverAtBoundary = atBoundary.Items.Single(i => i.Key.Value == nonExpiringGrant.Key);
            Assert.True(expiringAtBoundary.IsExpired);
            Assert.Equal("Expired", expiringAtBoundary.ExpirationFormatted);
            Assert.False(neverAtBoundary.IsExpired);
            Assert.Equal("Never", neverAtBoundary.ExpirationFormatted);
        });
    }

    /// <summary>
    ///     Documents the intentional change from mid-string substring matching to SARGable prefix
    ///     matching for <see cref="GrantFilter.SubjectId" />, <see cref="GrantFilter.ClientId" />,
    ///     and <see cref="GrantFilter.TypeFilter" />.
    /// </summary>
    [Fact]
    public async Task GetGrantsAsync_UsesPrefixMatchingForSubjectClientAndType()
    {
        string tag = $"grant-prefix-{Guid.NewGuid():N}";
        PersistedGrant target = MakeGrant($"{tag}-key-1", $"{tag}-client-alpha", $"{tag}-subject-alpha",
            "refresh_token");
        PersistedGrant other = MakeGrant($"{tag}-key-2", $"{tag}-client-beta", $"{tag}-subject-beta",
            "user_consent");
        await SeedAsync(new[] { target, other });

        await _factory.RunInScopeAsync(async sp =>
        {
            IGrantListService service = sp.GetRequiredService<IGrantListService>();

            ListResult<GrantListItem> prefixMatch = await service.GetGrantsAsync(
                new GrantFilter(
                    SubjectId: UserId.Create($"{tag}-subject-al"),
                    ClientId: ClientId.Create($"{tag}-client-al"),
                    TypeFilter: "refresh"),
                Pagination.From(1, 10));

            GrantListItem item = Assert.Single(prefixMatch.Items);
            Assert.Equal(target.Key, item.Key.Value);

            ListResult<GrantListItem> midStringSubject = await service.GetGrantsAsync(
                new GrantFilter(SubjectId: UserId.Create("subject-alpha")),
                Pagination.From(1, 10));
            Assert.Empty(midStringSubject.Items);

            ListResult<GrantListItem> midStringClient = await service.GetGrantsAsync(
                new GrantFilter(ClientId: ClientId.Create("client-alpha")),
                Pagination.From(1, 10));
            Assert.Empty(midStringClient.Items);

            ListResult<GrantListItem> midStringType = await service.GetGrantsAsync(
                new GrantFilter(TypeFilter: "token"),
                Pagination.From(1, 10));
            Assert.Empty(midStringType.Items);
        });
    }

    [Theory]
    [InlineData("SubjectId", true)]
    [InlineData("ClientId", false)]
    [InlineData("TypeFilter", false)]
    public async Task GetGrantsAsync_FilteredQueries_UsePrefixLikeWithoutLeadingWildcard(
        string filterKind,
        bool assertSqliteIndexSeek)
    {
        GrantFilter filter = filterKind switch
        {
            "SubjectId" => new GrantFilter(SubjectId: UserId.Create("subject-prefix")),
            "ClientId" => new GrantFilter(ClientId: ClientId.Create("client-prefix")),
            "TypeFilter" => new GrantFilter(TypeFilter: "refresh"),
            _ => throw new ArgumentOutOfRangeException(nameof(filterKind))
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            DbConnection connection = grantDb.Database.GetDbConnection();

            var capture = new SqlCaptureInterceptor();
            var optionsServices = new ServiceCollection()
                .AddSingleton(new OperationalStoreOptions())
                .BuildServiceProvider();

            try
            {
                DbContextOptions<PersistedGrantDbContext> options =
                    new DbContextOptionsBuilder<PersistedGrantDbContext>()
                        .UseApplicationServiceProvider(optionsServices)
                        .UseSqlite(connection)
                        .AddInterceptors(capture)
                        .Options;

                await using var interceptedDb = new PersistedGrantDbContext(options);
                var service = new GrantListService(
                    interceptedDb,
                    sp.GetRequiredService<ConfigurationDbContext>(),
                    sp.GetRequiredService<IAuditWriter>(),
                    sp.GetRequiredService<TimeProvider>());

                await service.GetGrantsAsync(filter, Pagination.From(1, 20));

                Assert.Equal(2, capture.Commands.Count);

                foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
                {
                    Assert.Contains("LIKE", sql, StringComparison.OrdinalIgnoreCase);
                    foreach ((string _, object? value) in parameters)
                    {
                        if (value is string s && s.Contains('%'))
                        {
                            Assert.False(s.StartsWith('%'),
                                $"Leading-wildcard LIKE pattern '{s}' defeats B-tree index seeks. SQL: {sql}");
                            Assert.EndsWith("%", s, StringComparison.Ordinal);
                        }
                    }

                    if (assertSqliteIndexSeek)
                    {
                        List<string> planLines = await ExplainQueryPlanAsync(connection, sql, parameters);
                        Assert.Contains(planLines, line =>
                            line.Contains("IX_PersistedGrants_SubjectId_", StringComparison.Ordinal));
                        Assert.DoesNotContain(planLines, line =>
                            line.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            finally
            {
                await optionsServices.DisposeAsync();
            }
        });
    }

    private static async Task<List<string>> ExplainQueryPlanAsync(
        DbConnection connection,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        string explainSql = sql;
        var remainingParameters = new List<(string Name, object? Value)>();

        foreach ((string name, object? value) in parameters)
        {
            if (value is string s && Regex.IsMatch(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    RegexOptions.IgnoreCase))
            {
                string escapedLiteral = $"'{s.Replace("'", "''", StringComparison.Ordinal)}'";
                explainSql = Regex.Replace(explainSql, $@"\bLIKE\s+{Regex.Escape(name)}\b",
                    $"LIKE {escapedLiteral}", RegexOptions.IgnoreCase);
            }
            else
            {
                remainingParameters.Add((name, value));
            }
        }

        await using (DbCommand pragmaOn = connection.CreateCommand())
        {
            pragmaOn.CommandText = "PRAGMA case_sensitive_like = ON;";
            await pragmaOn.ExecuteNonQueryAsync();
        }

        try
        {
            await using DbCommand explainCommand = connection.CreateCommand();
            explainCommand.CommandText = $"EXPLAIN QUERY PLAN {explainSql}";
            foreach ((string name, object? value) in remainingParameters)
            {
                DbParameter parameter = explainCommand.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                explainCommand.Parameters.Add(parameter);
            }

            List<string> planLines = [];
            await using DbDataReader reader = await explainCommand.ExecuteReaderAsync();
            while (await reader.ReadAsync()) planLines.Add(reader.GetString(3));
            return planLines;
        }
        finally
        {
            await using DbCommand pragmaOff = connection.CreateCommand();
            pragmaOff.CommandText = "PRAGMA case_sensitive_like = OFF;";
            await pragmaOff.ExecuteNonQueryAsync();
        }
    }

    private sealed class SqlCaptureInterceptor : DbCommandInterceptor
    {
        public List<(string Sql, IReadOnlyList<(string Name, object? Value)> Parameters)> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var parameters = command.Parameters
                .Cast<DbParameter>()
                .Select(p => (p.ParameterName, p.Value))
                .ToArray();
            Commands.Add((command.CommandText, parameters));
            return ValueTask.FromResult(result);
        }
    }
}