using System.Data.Common;
using System.Text.RegularExpressions;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services.AuditLogs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.AuditLogs;

public class AuditLogListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public AuditLogListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static AuditLogEntry MakeEntry(
        string actorSubjectId,
        string action,
        string targetId = "target-1",
        string category = "Client",
        AuditOutcome outcome = AuditOutcome.Succeeded,
        string? correlationId = null,
        DateTime? timestamp = null) => new()
    {
        ActorSubjectId = actorSubjectId,
        ActorName = $"{actorSubjectId}@sales.local",
        TargetId = targetId,
        TargetName = targetId,
        Category = category,
        Action = action,
        Outcome = outcome,
        IsSuccess = outcome == AuditOutcome.Succeeded,
        CorrelationId = correlationId ?? $"corr-{Guid.NewGuid():N}",
        Timestamp = timestamp ?? DateTime.UtcNow
    };

    private async Task SeedAsync(IEnumerable<AuditLogEntry> entries)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            dbContext.AuditLogEntries.AddRange(entries);
            await dbContext.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnEntriesOrderedByTimestampDescending_When_GetAuditLogEntries()
    {
        string tag = $"audit-order-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry(tag, $"{tag}-older", timestamp: DateTime.UtcNow.AddHours(-2)),
            MakeEntry(tag, $"{tag}-newer", timestamp: DateTime.UtcNow.AddHours(-1))
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result =
                await service.GetAuditLogEntriesAsync(new AuditLogFilter { ActorSubjectId = tag },
                    Pagination.From(1, 10));

            Assert.Equal(new[] { $"{tag}-newer", $"{tag}-older" }, result.Items.Select(item => item.Action.Value));
        });
    }

    [Fact]
    public async Task Should_ApplyStructuredFiltersTogether_When_GetAuditLogEntries()
    {
        string tag = $"audit-filter-{Guid.NewGuid():N}";
        AuditLogEntry matching = MakeEntry(tag, "Update", $"{tag}-target", "Client", AuditOutcome.Denied,
            $"{tag}-correlation");
        AuditLogEntry wrongOutcome = MakeEntry(tag, "Update", $"{tag}-target", "Client", AuditOutcome.Succeeded,
            $"{tag}-correlation");
        AuditLogEntry unrelated = MakeEntry($"{tag}-other", "Delete", $"{tag}-other-target", "User",
            AuditOutcome.Failed, $"{tag}-other-correlation");
        await SeedAsync(new[] { matching, wrongOutcome, unrelated });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = tag[..^2],
                TargetId = $"{tag}-tar",
                Category = AuditCategory.Client,
                Action = AuditAction.Update,
                Outcome = AuditOutcome.Denied,
                CorrelationId = $"{tag}-correlation"
            }, Pagination.From(1, 10));

            Assert.Single(result.Items);
            Assert.Equal(matching.CorrelationId, result.Items[0].CorrelationId);
        });
    }

    /// <summary>
    ///     Documents the intentional change from mid-string substring matching to SARGable prefix
    ///     matching for <see cref="AuditLogFilter.ActorSubjectId" /> and <see cref="AuditLogFilter.TargetId" />.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_UsePrefixMatchingForActorAndTarget_When_GetAuditLogEntries(bool actor)
    {
        string tag = $"audit-partial-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry($"{tag}-Alice-Admin", "Update", $"{tag}-target-123"),
            MakeEntry($"{tag}-other", "Update", $"{tag}-other")
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            // Prefix match (case-insensitive) succeeds.
            ListResult<AuditLogListItem> prefixResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = actor ? $"{tag}-alice" : null,
                TargetId = actor ? null : $"{tag}-target"
            }, Pagination.From(1, 10));

            Assert.Single(prefixResult.Items);

            // Mid-string substring no longer matches because leading-wildcard LIKE is disallowed.
            ListResult<AuditLogListItem> substringResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = actor ? "alice-admin" : null,
                TargetId = actor ? null : "target-123"
            }, Pagination.From(1, 10));

            Assert.Empty(substringResult.Items);
        });
    }

    [Fact]
    public async Task Should_ReturnEmptyResultWhenNoFilterMatches_When_GetAuditLogEntries()
    {
        string tag = $"audit-nomatch-{Guid.NewGuid():N}";
        await SeedAsync(new[] { MakeEntry(tag, "Update", category: "Client") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result = await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { Category = AuditCategory.Create($"{tag}-no-match") }, Pagination.From(1, 10));

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        });
    }

    [Fact]
    public async Task Should_PaginateFilteredEntries_When_GetAuditLogEntries()
    {
        string tag = $"audit-page-{Guid.NewGuid():N}";
        await SeedAsync(Enumerable.Range(1, 5)
            .Select(i => MakeEntry(tag, $"{tag}-action-{i}", timestamp: DateTime.UtcNow.AddMinutes(-i))));

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            var filter = new AuditLogFilter { ActorSubjectId = tag };
            ListResult<AuditLogListItem> page1 = await service.GetAuditLogEntriesAsync(filter, Pagination.From(1, 2));
            ListResult<AuditLogListItem> page3 = await service.GetAuditLogEntriesAsync(filter, Pagination.From(3, 2));

            Assert.Equal(2, page1.Items.Count);
            Assert.Equal(5, page1.TotalCount);
            Assert.Single(page3.Items);
            Assert.True(page3.HasPreviousPage);
            Assert.False(page3.HasNextPage);
        });
    }

    [Theory]
    [InlineData("ActorSubjectId", "IX_AuditLogEntries_ActorSubjectId_Timestamp", false)]
    [InlineData("TargetId", "IX_AuditLogEntries_TargetId_Timestamp", false)]
    [InlineData("Outcome", "IX_AuditLogEntries_Outcome_Timestamp", true)]
    [InlineData("Action", "IX_AuditLogEntries_Action_Timestamp", true)]
    public async Task Should_UseExpectedIndexWithoutLeadingWildcard_When_GetAuditLogEntriesWithFilteredQuery(
        string filterKind,
        string expectedIndexName,
        bool assertNoTempSort)
    {
        AuditLogFilter filter = filterKind switch
        {
            "ActorSubjectId" => new AuditLogFilter { ActorSubjectId = "actor-prefix" },
            "TargetId" => new AuditLogFilter { TargetId = "target-prefix" },
            "Outcome" => new AuditLogFilter { Outcome = AuditOutcome.Denied },
            "Action" => new AuditLogFilter { Action = AuditAction.Update },
            _ => throw new ArgumentOutOfRangeException(nameof(filterKind))
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());

            var capture = new SqlCaptureInterceptor();
            DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite(connection)
                .AddInterceptors(capture)
                .Options;

            await using var interceptedDb = new ApplicationDbContext(options);
            var store = new EfAdminAuditStore(interceptedDb);

            await store.GetEntriesAsync(filter, Pagination.From(1, 20));

            Assert.Equal(2, capture.Commands.Count);

            foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
            {
                if (sql.Contains("LIKE", StringComparison.OrdinalIgnoreCase))
                {
                    foreach ((string _, object? value) in parameters)
                    {
                        if (value is string s && s.Contains('%'))
                        {
                            Assert.False(s.StartsWith('%'),
                                $"Leading-wildcard LIKE pattern '{s}' defeats B-tree index seeks. SQL: {sql}");
                            Assert.EndsWith("%", s, StringComparison.Ordinal);
                        }
                    }
                }

                List<string> planLines = await ExplainQueryPlanAsync(connection, sql, parameters);
                Assert.Contains(planLines, line =>
                    line.Contains($"USING INDEX {expectedIndexName}", StringComparison.Ordinal) ||
                    line.Contains($"USING COVERING INDEX {expectedIndexName}", StringComparison.Ordinal));
                Assert.DoesNotContain(planLines, line =>
                    line.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase));

                if (assertNoTempSort && sql.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.DoesNotContain(planLines, line =>
                        line.Contains("USE TEMP B-TREE FOR ORDER BY", StringComparison.Ordinal));
                }
            }
        });
    }

    private static async Task<List<string>> ExplainQueryPlanAsync(
        DbConnection connection,
        string sql,
        IReadOnlyList<(string Name, object? Value)> parameters)
    {
        // SQLite only applies its LIKE range-index optimization when the pattern is a literal
        // and case_sensitive_like matches the BINARY index collation. Inlining bound LIKE patterns
        // here lets EXPLAIN QUERY PLAN prove B-tree index eligibility and fail if leading '%' returns.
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