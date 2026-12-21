using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services;

public static class DbContextExecutionExtensions
{
    /// <summary>
    ///     Executes an asynchronous operation inside the <see cref="DbContext" />'s configured
    ///     <see cref="IExecutionStrategy" />, clearing <see cref="DbContext.ChangeTracker" /> before each attempt
    ///     so retries never reuse stale tracked state from a failed attempt.
    /// </summary>
    public static Task ExecuteWithRetryAsync(
        this DbContext dbContext,
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(operation);

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            state: (dbContext, operation),
            operation: static async (_, state, ct) =>
            {
                state.dbContext.ChangeTracker.Clear();
                await state.operation(ct);
                return true;
            },
            verifySucceeded: null,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    ///     Executes an asynchronous operation returning a value inside the <see cref="DbContext" />'s configured
    ///     <see cref="IExecutionStrategy" />, clearing <see cref="DbContext.ChangeTracker" /> before each attempt
    ///     so retries never reuse stale tracked state from a failed attempt.
    /// </summary>
    public static Task<TResult> ExecuteWithRetryAsync<TResult>(
        this DbContext dbContext,
        Func<CancellationToken, Task<TResult>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(operation);

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            state: (dbContext, operation),
            operation: static async (_, state, ct) =>
            {
                state.dbContext.ChangeTracker.Clear();
                return await state.operation(ct);
            },
            verifySucceeded: null,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    ///     Executes an asynchronous transactional operation inside the <see cref="DbContext" />'s configured
    ///     <see cref="IExecutionStrategy" />, clearing <see cref="DbContext.ChangeTracker" /> and opening a fresh
    ///     <see cref="IDbContextTransaction" /> (using <paramref name="isolationLevel" /> when specified) before each
    ///     attempt.
    /// </summary>
    public static Task ExecuteInTransactionAsync(
        this DbContext dbContext,
        Func<IDbContextTransaction, CancellationToken, Task> operation,
        IsolationLevel? isolationLevel = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(operation);

        return dbContext.ExecuteWithRetryAsync(
            async ct =>
            {
                await using IDbContextTransaction transaction = isolationLevel.HasValue
                    ? await dbContext.Database.BeginTransactionAsync(isolationLevel.Value, ct)
                    : await dbContext.Database.BeginTransactionAsync(ct);

                await operation(transaction, ct);
            },
            cancellationToken);
    }

    /// <summary>
    ///     Executes an asynchronous transactional operation returning a value inside the <see cref="DbContext" />'s
    ///     configured <see cref="IExecutionStrategy" />, clearing <see cref="DbContext.ChangeTracker" /> and opening
    ///     a fresh <see cref="IDbContextTransaction" /> (using <paramref name="isolationLevel" /> when specified)
    ///     before each attempt.
    /// </summary>
    public static Task<TResult> ExecuteInTransactionAsync<TResult>(
        this DbContext dbContext,
        Func<IDbContextTransaction, CancellationToken, Task<TResult>> operation,
        IsolationLevel? isolationLevel = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(operation);

        return dbContext.ExecuteWithRetryAsync(
            async ct =>
            {
                await using IDbContextTransaction transaction = isolationLevel.HasValue
                    ? await dbContext.Database.BeginTransactionAsync(isolationLevel.Value, ct)
                    : await dbContext.Database.BeginTransactionAsync(ct);

                return await operation(transaction, ct);
            },
            cancellationToken);
    }
}
