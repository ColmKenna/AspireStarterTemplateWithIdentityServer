using System.Data;
using System.Data.Common;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public sealed class ConfigurationStoreTransactionRunnerTests : IAsyncLifetime
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly RecordingTransactionInterceptor _transactionInterceptor = new();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        await using ConfigurationDbContext context = CreateContext(attachInterceptor: false);
        await context.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task ExecuteSerializableAsync_WhenCommitRequested_PersistsChangesAndCommitsSerializableTransaction()
    {
        await using ConfigurationDbContext context = CreateContext();

        string result = await context.ExecuteSerializableAsync(ct =>
        {
            context.ApiScopes.Add(new ApiScope { Name = "orders.read", DisplayName = "Orders Read" });
            return Task.FromResult(TransactionOutcome.Commit("committed"));
        }, CancellationToken.None);

        Assert.Equal("committed", result);
        Assert.Equal([IsolationLevel.Serializable], _transactionInterceptor.IsolationLevels);
        Assert.Equal(1, _transactionInterceptor.CommitCount);
        Assert.Equal(0, _transactionInterceptor.RollbackCount);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.True(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "orders.read"));
    }

    [Fact]
    public async Task ExecuteSerializableAsync_WhenRollbackRequested_RollsBackExplicitlyWithoutSavingChanges()
    {
        await using ConfigurationDbContext context = CreateContext();

        string result = await context.ExecuteSerializableAsync(ct =>
        {
            context.ApiScopes.Add(new ApiScope { Name = "orders.denied", DisplayName = "Orders Denied" });
            return Task.FromResult(TransactionOutcome.Rollback("denied"));
        }, CancellationToken.None);

        Assert.Equal("denied", result);
        Assert.Equal([IsolationLevel.Serializable], _transactionInterceptor.IsolationLevels);
        Assert.Equal(0, _transactionInterceptor.CommitCount);
        Assert.Equal(1, _transactionInterceptor.RollbackCount);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.False(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "orders.denied"));
    }

    [Fact]
    public async Task ExecuteSerializableAsync_WhenTransientFailureRetries_ClearsChangeTrackerBetweenAttempts()
    {
        await using ConfigurationDbContext context = CreateContext(useRetryingStrategy: true);
        int attempts = 0;
        int trackedEntriesOnRetry = -1;

        string result = await context.ExecuteSerializableAsync(ct =>
        {
            attempts++;
            if (attempts == 1)
            {
                context.ApiScopes.Add(new ApiScope { Name = "stale.scope", DisplayName = "Stale" });
                throw new TransientTestException("Simulated transient failure");
            }

            trackedEntriesOnRetry = context.ChangeTracker.Entries().Count();
            context.ApiScopes.Add(new ApiScope { Name = "retried.scope", DisplayName = "Retried" });
            return Task.FromResult(TransactionOutcome.Commit("recovered"));
        }, CancellationToken.None);

        Assert.Equal("recovered", result);
        Assert.Equal(2, attempts);
        Assert.Equal(0, trackedEntriesOnRetry);
        Assert.Equal(1, _transactionInterceptor.CommitCount);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.False(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "stale.scope"));
        Assert.True(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "retried.scope"));
    }

    [Fact]
    public async Task ExecuteSerializableAsync_WhenActionThrows_PropagatesExceptionWithoutCommitting()
    {
        await using ConfigurationDbContext context = CreateContext();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            context.ExecuteSerializableAsync<string>(ct =>
            {
                context.ApiScopes.Add(new ApiScope { Name = "failed.scope", DisplayName = "Failed" });
                throw new InvalidOperationException("Boom");
            }, CancellationToken.None));

        Assert.Equal("Boom", exception.Message);
        Assert.Equal(0, _transactionInterceptor.CommitCount);
        Assert.Null(context.Database.CurrentTransaction);

        await using ConfigurationDbContext verifyContext = CreateContext();
        Assert.False(await verifyContext.ApiScopes.AnyAsync(s => s.Name == "failed.scope"));
    }

    private ConfigurationDbContext CreateContext(bool useRetryingStrategy = false, bool attachInterceptor = true)
    {
        DbContextOptionsBuilder<ConfigurationDbContext> builder = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite(_connection);

        if (attachInterceptor)
            builder.AddInterceptors(_transactionInterceptor);

        if (useRetryingStrategy)
            builder.ReplaceService<IExecutionStrategyFactory, TransientRetryingExecutionStrategyFactory>();

        return new ConfigurationDbContext(builder.Options)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    private sealed class TransientTestException(string message) : Exception(message);

    private sealed class TransientRetryingExecutionStrategyFactory(ExecutionStrategyDependencies dependencies)
        : IExecutionStrategyFactory
    {
        public IExecutionStrategy Create() => new TransientRetryingExecutionStrategy(dependencies);
    }

    private sealed class TransientRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 2, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TransientTestException;
    }

    private sealed class RecordingTransactionInterceptor : DbTransactionInterceptor
    {
        public List<IsolationLevel> IsolationLevels { get; } = [];
        public int CommitCount { get; private set; }
        public int RollbackCount { get; private set; }

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            IsolationLevels.Add(eventData.IsolationLevel);
            return base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            CommitCount++;
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            RollbackCount++;
            return base.TransactionRolledBackAsync(transaction, eventData, cancellationToken);
        }
    }
}
