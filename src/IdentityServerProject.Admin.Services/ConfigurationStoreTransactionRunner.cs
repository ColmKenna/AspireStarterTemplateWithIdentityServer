using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services;

internal readonly record struct TransactionOutcome<TResult>(bool ShouldCommit, TResult Result);

internal static class TransactionOutcome
{
    public static TransactionOutcome<TResult> Commit<TResult>(TResult result) => new(true, result);

    public static TransactionOutcome<TResult> Rollback<TResult>(TResult result) => new(false, result);
}

internal static class ConfigurationStoreTransactionRunner
{
    public static Task<TResult> ExecuteSerializableAsync<TResult>(
        this ConfigurationDbContext dbContext,
        Func<CancellationToken, Task<TransactionOutcome<TResult>>> action,
        CancellationToken cancellationToken)
    {
        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            (dbContext, action),
            static async (_, state, ct) =>
            {
                state.dbContext.ChangeTracker.Clear();
                await using IDbContextTransaction transaction =
                    await state.dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

                TransactionOutcome<TResult> outcome = await state.action(ct);
                if (!outcome.ShouldCommit)
                {
                    await transaction.RollbackAsync(ct);
                    return outcome.Result;
                }

                await state.dbContext.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
                return outcome.Result;
            },
            verifySucceeded: null,
            cancellationToken);
    }
}
