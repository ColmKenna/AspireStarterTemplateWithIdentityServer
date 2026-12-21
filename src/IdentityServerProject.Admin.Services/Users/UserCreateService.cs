using IdentityServerProject.Services.AuditLogs;

namespace IdentityServerProject.Services.Users;

public sealed class UserCreateService(
    IIdentityUserAdministrationStore store,
    IAuditWriter auditWriter) : IUserCreateService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.User);
    private readonly IIdentityUserAdministrationStore _store = store;

    public async Task<UserCreateResult> CreateUserAsync(UserCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        string userName = input.UserName?.Trim() ?? string.Empty;

        try
        {
            UserCreateOutcome outcome = await _store.CreateUserAsync(input, cancellationToken);
            UserCreateResult result = outcome.Result;
            AuditReasonCode reasonCode = outcome.ReasonCode;

            if (!result.Success)
                return await _audit.AuditDeniedAsync(
                    AuditAction.Create, reasonCode, userName, userName,
                    "User creation validation failed.", result, cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.Create, result.UserId, userName,
                $"Created user '{userName}'", cancellationToken);

            return result;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Create, userName, userName, ex, cancellationToken);
            throw;
        }
    }
}