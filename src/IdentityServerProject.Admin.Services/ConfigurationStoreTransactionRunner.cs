using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;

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
        return dbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            TransactionOutcome<TResult> outcome = await action(ct);
            if (!outcome.ShouldCommit)
            {
                await transaction.RollbackAsync(ct);
                return outcome.Result;
            }

            await dbContext.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return outcome.Result;
        }, IsolationLevel.Serializable, cancellationToken);
    }
}
