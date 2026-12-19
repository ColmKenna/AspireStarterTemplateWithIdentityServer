using System.Text.Json;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IdentityServerProject.Services.AuditLogs;

public sealed class AuditWriter(
    IServiceScopeFactory scopeFactory,
    ILogger<AuditWriter> logger,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider) : IAuditWriter
{
    private readonly IHttpContextAccessor _httpContextAccessor = httpContextAccessor;
    private readonly ILogger<AuditWriter> _logger = logger;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly TimeProvider _timeProvider = timeProvider;

    public async Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        HttpContext? context = _httpContextAccessor.HttpContext;
        (string actorSubjectId, string actorName) = AuditActorResolver.Resolve(context?.User);
        string correlationId = context?.TraceIdentifier ?? string.Empty;
        string? ipAddress = context?.Connection.RemoteIpAddress?.ToString();
        DateTime timestamp = _timeProvider.GetUtcNow().UtcDateTime;

        LogLevel logLevel = auditEvent.Outcome switch
        {
            AuditOutcome.Succeeded => LogLevel.Information,
            AuditOutcome.Denied => LogLevel.Warning,
            _ => LogLevel.Error
        };

        // Log to telemetry first (Fallback Policy): the structured log is the durable
        // record if the subsequent database write below fails.
        _logger.Log(
            logLevel,
            "AUDIT [{Category}/{Action}] Outcome: {Outcome} ({ReasonCode}) | Actor: {ActorName} ({ActorSubjectId}) | Target: {TargetName} ({TargetId}) | Details: {Details}",
            auditEvent.Category, auditEvent.Action, auditEvent.Outcome, auditEvent.ReasonCode,
            actorName, actorSubjectId, auditEvent.TargetName, auditEvent.TargetId, auditEvent.Details);

        try
        {
            // A fresh scope (and hence a fresh store instance) so this write never shares a
            // connection/transaction with whatever the caller's own scope was mid-way through -
            // including a transaction that caller just rolled back.
            using IServiceScope scope = _scopeFactory.CreateScope();
            IAdminAuditStore store = scope.ServiceProvider.GetRequiredService<IAdminAuditStore>();

            var record = new AuditLogRecord(
                timestamp,
                correlationId,
                UserId.Create(actorSubjectId),
                actorName,
                ipAddress,
                auditEvent.Category,
                auditEvent.Action,
                auditEvent.Outcome,
                auditEvent.ReasonCode,
                auditEvent.Outcome == AuditOutcome.Succeeded,
                auditEvent.TargetId,
                auditEvent.TargetName,
                SerializeAuditValue(auditEvent.OldValues),
                SerializeAuditValue(auditEvent.NewValues),
                auditEvent.Details);

            await store.WriteAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            // Telemetry Fallback policy: the structured log above already captured this
            // event, so a persistence failure here must not fail the caller's mutation.
            _logger.LogError(
                "Failed to persist audit log entry for action {Category}/{Action} on {TargetName} ({ExceptionType}). The telemetry log was successfully recorded.",
                auditEvent.Category,
                auditEvent.Action,
                auditEvent.TargetName,
                ex.GetType().Name);
        }
    }

    private static string? SerializeAuditValue(object? value)
    {
        if (value is null)
            return null;

        return value is IAuditValue
            ? JsonSerializer.Serialize(value, value.GetType(), AuditJsonOptions.Default)
            : "{\"redacted\":true}";
    }
}