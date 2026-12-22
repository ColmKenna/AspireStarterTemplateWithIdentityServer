namespace IdentityServerProject.Services.AuditLogs;

internal readonly struct CategoryAuditHelper(IAuditWriter auditWriter, AuditCategory category)
{
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly AuditCategory _category = category;

    public Task AuditDeniedAsync(
        AuditAction action,
        AuditReasonCode reasonCode,
        string? targetId,
        string? targetName,
        string? details,
        CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(new AdminAuditEvent(
            _category, action, AuditOutcome.Denied, reasonCode,
            targetId, targetName, Details: details), cancellationToken);

    public async Task<T> AuditDeniedAsync<T>(
        AuditAction action,
        AuditReasonCode reasonCode,
        string? targetId,
        string? targetName,
        string? details,
        T result,
        CancellationToken cancellationToken)
    {
        await AuditDeniedAsync(action, reasonCode, targetId, targetName, details, cancellationToken);
        return result;
    }

    public Task AuditSucceededAsync(
        AuditAction action,
        string? targetId,
        string? targetName,
        string? details,
        CancellationToken cancellationToken)
        => AuditSucceededAsync(action, targetId, targetName, details, oldValues: null, newValues: null,
            cancellationToken);

    public Task AuditSucceededAsync(
        AuditAction action,
        string? targetId,
        string? targetName,
        string? details,
        object? oldValues,
        object? newValues,
        CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(new AdminAuditEvent(
            _category, action, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            targetId, targetName, oldValues, newValues, details), cancellationToken);

    public async Task<T> ExecuteAuditedAsync<T>(
        AuditAction action,
        string? targetId,
        string? targetName,
        Func<Task<T>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation();
        }
        catch (Exception ex)
        {
            await AuditFailedAsync(action, targetId, targetName, ex, cancellationToken);
            throw;
        }
    }

    public Task AuditFailedAsync(
        AuditAction action,
        string? targetId,
        string? targetName,
        string? details,
        CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(new AdminAuditEvent(
            _category, action, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
            targetId, targetName, Details: details), cancellationToken);

    public async Task AuditFailedAsync(
        AuditAction action,
        string? targetId,
        string? targetName,
        Exception ex,
        CancellationToken cancellationToken)
    {
        // Precedence: the innermost catch that knows the target's display name wins. This marker
        // lets it claim the audit event so an outer ExecuteAuditedAsync wrapper - which may only
        // have the ID - does not overwrite a named entry with an unnamed one. The wrapper remains
        // the fallback for exceptions thrown before the entity is loaded.
        string marker = $"IdentityServerProject.Audit.{_category.Value}.Failed";
        if (ex.Data.Contains(marker))
            return;

        ex.Data[marker] = true;
        await AuditFailedAsync(action, targetId, targetName,
            $"Unexpected error ({ex.GetType().Name})", cancellationToken);
    }
}
