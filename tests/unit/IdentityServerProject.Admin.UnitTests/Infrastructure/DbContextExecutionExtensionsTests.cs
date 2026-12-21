using System.Data;
using System.Data.Common;
using IdentityServerProject.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public class DbContextExecutionExtensionsTests
{
    private sealed class TestEntity
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    private sealed class TestDbContext(DbContextOptions<TestDbContext> options) : DbContext(options)
    {
        public DbSet<TestEntity> Items => Set<TestEntity>();
    }

    private sealed class SimulatedTransientException() : Exception("Simulated transient failure");

    private sealed class TestRetryingExecutionStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 3, maxRetryDelay: TimeSpan.FromMilliseconds(1))
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is SimulatedTransientException;
    }

    private sealed class IsolationLevelCapturingInterceptor : DbTransactionInterceptor
    {
        public List<IsolationLevel> StartingIsolationLevels { get; } = [];

        public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
            DbConnection connection,
            TransactionStartingEventData eventData,
            InterceptionResult<DbTransaction> result,
            CancellationToken cancellationToken = default)
        {
            StartingIsolationLevels.Add(eventData.IsolationLevel);
            return base.TransactionStartingAsync(connection, eventData, result, cancellationToken);
        }
    }

    private static (SqliteConnection Connection, TestDbContext Context, IsolationLevelCapturingInterceptor Interceptor)
        CreateContext(bool useRetryingStrategy = false)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        var interceptor = new IsolationLevelCapturingInterceptor();
        var optionsBuilder = new DbContextOptionsBuilder<TestDbContext>()
            .AddInterceptors(interceptor);

        if (useRetryingStrategy)
        {
            optionsBuilder.UseSqlite(connection,
                b => b.ExecutionStrategy(deps => new TestRetryingExecutionStrategy(deps)));
        }
        else
        {
            optionsBuilder.UseSqlite(connection);
        }

        var context = new TestDbContext(optionsBuilder.Options);
        context.Database.EnsureCreated();
        return (connection, context, interceptor);
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_ClearsChangeTrackerBeforeEachAttempt()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext(useRetryingStrategy: true);
        await using (connection)
        await using (context)
        {
            context.Items.Add(new TestEntity { Name = "stale-before-call" });
            Assert.NotEmpty(context.ChangeTracker.Entries());

            var trackedCountsPerAttempt = new List<int>();
            int attempt = 0;

            await context.ExecuteWithRetryAsync(async ct =>
            {
                attempt++;
                trackedCountsPerAttempt.Add(context.ChangeTracker.Entries().Count());
                context.Items.Add(new TestEntity { Name = $"attempt-{attempt}" });

                if (attempt == 1)
                    throw new SimulatedTransientException();

                await context.SaveChangesAsync(ct);
            });

            Assert.Equal([0, 0], trackedCountsPerAttempt);
            Assert.Equal(2, attempt);
            List<string> savedNames = await context.Items.AsNoTracking().Select(i => i.Name).ToListAsync();
            Assert.Equal(["attempt-2"], savedNames);
        }
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_Generic_ClearsChangeTrackerAndReturnsResult()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext(useRetryingStrategy: true);
        await using (connection)
        await using (context)
        {
            context.Items.Add(new TestEntity { Name = "stale" });

            int attempt = 0;
            string result = await context.ExecuteWithRetryAsync(async ct =>
            {
                attempt++;
                Assert.Empty(context.ChangeTracker.Entries());
                context.Items.Add(new TestEntity { Name = $"value-{attempt}" });

                if (attempt == 1)
                    throw new SimulatedTransientException();

                await context.SaveChangesAsync(ct);
                return $"saved-{attempt}";
            });

            Assert.Equal("saved-2", result);
            Assert.Equal(2, attempt);
            Assert.Equal(["value-2"], await context.Items.AsNoTracking().Select(i => i.Name).ToListAsync());
        }
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_DefaultIsolation_ClearsChangeTrackerAndCommits()
    {
        (SqliteConnection connection, TestDbContext context, IsolationLevelCapturingInterceptor interceptor) =
            CreateContext();
        await using (connection)
        await using (context)
        {
            context.Items.Add(new TestEntity { Name = "stale" });

            await context.ExecuteInTransactionAsync(async (transaction, ct) =>
            {
                Assert.Empty(context.ChangeTracker.Entries());
                Assert.NotNull(transaction);

                context.Items.Add(new TestEntity { Name = "committed" });
                await context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            });

            Assert.Single(interceptor.StartingIsolationLevels);
            Assert.Equal(IsolationLevel.Unspecified, interceptor.StartingIsolationLevels[0]);
            Assert.Equal(["committed"], await context.Items.AsNoTracking().Select(i => i.Name).ToListAsync());
        }
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_SerializableIsolation_UsesSerializableAndReturnsResult()
    {
        (SqliteConnection connection, TestDbContext context, IsolationLevelCapturingInterceptor interceptor) =
            CreateContext();
        await using (connection)
        await using (context)
        {
            context.Items.Add(new TestEntity { Name = "stale" });

            int savedId = await context.ExecuteInTransactionAsync(async (transaction, ct) =>
            {
                Assert.Empty(context.ChangeTracker.Entries());

                var entity = new TestEntity { Name = "serializable-item" };
                context.Items.Add(entity);
                await context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return entity.Id;
            }, IsolationLevel.Serializable);

            Assert.True(savedId > 0);
            Assert.Single(interceptor.StartingIsolationLevels);
            Assert.Equal(IsolationLevel.Serializable, interceptor.StartingIsolationLevels[0]);
            Assert.Equal(["serializable-item"], await context.Items.AsNoTracking().Select(i => i.Name).ToListAsync());
        }
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_PropagatesExceptionAndRollsBackUncommittedChanges()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext();
        await using (connection)
        await using (context)
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                context.ExecuteInTransactionAsync(async (_, ct) =>
                {
                    context.Items.Add(new TestEntity { Name = "rolled-back" });
                    await context.SaveChangesAsync(ct);
                    throw new InvalidOperationException("boom");
                }, IsolationLevel.Serializable));

            Assert.Equal("boom", ex.Message);
            Assert.Empty(await context.Items.AsNoTracking().ToListAsync());
        }
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_PropagatesException()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext();
        await using (connection)
        await using (context)
        {
            InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                context.ExecuteWithRetryAsync<int>(_ => throw new InvalidOperationException("retry-boom")));

            Assert.Equal("retry-boom", ex.Message);
        }
    }

    [Fact]
    public async Task ExecuteWithRetryAsync_ForwardsAndHonorsCancellationToken()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext();
        await using (connection)
        await using (context)
        {
            using var cts = new CancellationTokenSource();
            CancellationToken observedToken = default;

            await context.ExecuteWithRetryAsync(ct =>
            {
                observedToken = ct;
                return Task.CompletedTask;
            }, cts.Token);

            Assert.Equal(cts.Token, observedToken);

            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                context.ExecuteWithRetryAsync(ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                }, cts.Token));
        }
    }

    [Fact]
    public async Task ExecuteInTransactionAsync_ForwardsAndHonorsCancellationToken()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext();
        await using (connection)
        await using (context)
        {
            using var cts = new CancellationTokenSource();
            CancellationToken observedToken = default;

            await context.ExecuteInTransactionAsync(async (transaction, ct) =>
            {
                observedToken = ct;
                await transaction.CommitAsync(ct);
            }, IsolationLevel.Serializable, cts.Token);

            Assert.Equal(cts.Token, observedToken);

            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                context.ExecuteInTransactionAsync(async (transaction, ct) =>
                {
                    await transaction.CommitAsync(ct);
                }, IsolationLevel.Serializable, cts.Token));
        }
    }

    [Fact]
    public async Task GuardsAgainstNullArguments()
    {
        (SqliteConnection connection, TestDbContext context, _) = CreateContext();
        await using (connection)
        await using (context)
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                DbContextExecutionExtensions.ExecuteWithRetryAsync(null!, _ => Task.CompletedTask));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                context.ExecuteWithRetryAsync((Func<CancellationToken, Task>)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                DbContextExecutionExtensions.ExecuteWithRetryAsync<int>(null!, _ => Task.FromResult(1)));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                context.ExecuteWithRetryAsync((Func<CancellationToken, Task<int>>)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                DbContextExecutionExtensions.ExecuteInTransactionAsync(null!, (_, _) => Task.CompletedTask));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                context.ExecuteInTransactionAsync((Func<IDbContextTransaction, CancellationToken, Task>)null!));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                DbContextExecutionExtensions.ExecuteInTransactionAsync<int>(null!, (_, _) => Task.FromResult(1)));
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                context.ExecuteInTransactionAsync((Func<IDbContextTransaction, CancellationToken, Task<int>>)null!));
        }
    }
}
