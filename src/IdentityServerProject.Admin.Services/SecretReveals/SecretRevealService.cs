using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace IdentityServerProject.Services.SecretReveals;

public sealed class SecretRevealService : ISecretRevealService
{
    internal const string ProtectorPurpose = "IdentityServerProject.Admin.SecretReveal.v1";
    private const int CleanupBatchSize = 100;
    private const int HandleByteLength = 32;
    private const int HandleGenerationAttempts = 3;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly CategoryAuditHelper _audit;
    private readonly IAuditWriter _auditWriter;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly ILogger<SecretRevealService> _logger;
    private readonly IDataProtector _protector;

    private readonly ISecretRevealStore _store;
    private readonly TimeProvider _timeProvider;

    public SecretRevealService(
        ISecretRevealStore store,
        IDataProtectionProvider dataProtectionProvider,
        IHttpContextAccessor httpContextAccessor,
        TimeProvider timeProvider,
        IAuditWriter auditWriter,
        ILogger<SecretRevealService> logger)
    {
        _store = store;
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        _httpContextAccessor = httpContextAccessor;
        _timeProvider = timeProvider;
        _auditWriter = auditWriter;
        _audit = new CategoryAuditHelper(auditWriter, AuditCategory.SecretReveal);
        _logger = logger;
    }

    public async Task<SecretRevealTicket> IssueAsync(
        SecretRevealTarget target,
        string plaintext,
        CancellationToken cancellationToken = default)
    {
        SecretSecurityContext securityContext = await ValidateIssueInputsAsync(target, plaintext, cancellationToken);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = now.Add(Lifetime);
        string protectedPayload = BindingProtector(
            securityContext.ActorSubjectId.Value, securityContext.Purpose, securityContext.TargetId).Protect(plaintext);

        string handle = await TryInsertWithRetriesAsync(
            securityContext, protectedPayload, now, expiresUtc, cancellationToken);

        await AuditAsync(AuditAction.Issue, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            securityContext.TargetId, $"Issued {securityContext.Purpose} secret reveal.", cancellationToken);
        await TryCleanupExpiredAsync(now, cancellationToken);

        return new SecretRevealTicket(SecretRevealHandle.Create(handle), expiresUtc);
    }

    private async Task<SecretSecurityContext> ValidateIssueInputsAsync(
        SecretRevealTarget target,
        string plaintext,
        CancellationToken cancellationToken)
    {
        SecretRevealPurpose purpose = target.Purpose;
        string targetId = target.TargetId;
        string normalizedTarget = NormalizeTarget(targetId);
        ValidatePurpose(purpose);
        if (normalizedTarget.Length == 0)
            await ThrowMissingTargetIdAsync(targetId, cancellationToken);

        if (string.IsNullOrEmpty(plaintext))
            await ThrowMissingPlaintextAsync(normalizedTarget, nameof(plaintext), cancellationToken);

        UserId actorSubjectId = ResolveActorSubjectId();
        if (actorSubjectId.IsEmpty)
            await ThrowUnauthenticatedSubjectAsync(normalizedTarget, cancellationToken);

        return SecretSecurityContext.Create(actorSubjectId, purpose, normalizedTarget);
    }

    private async Task<string> TryInsertWithRetriesAsync(
        SecretSecurityContext securityContext,
        string protectedPayload,
        DateTimeOffset now,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; attempt <= HandleGenerationAttempts; attempt++)
        {
            (string handle, byte[] digest) = CreateHandle();

            SecretRevealInsertStatus insertStatus;
            try
            {
                insertStatus = await _store.TryInsertAsync(
                    digest, securityContext, protectedPayload, now, expiresUtc, cancellationToken);
            }
            catch (Exception ex)
            {
                await AuditAsync(AuditAction.Issue, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                    securityContext.TargetId, $"Secret reveal issuance failed ({ex.GetType().Name}).",
                    cancellationToken);
                throw;
            }

            if (insertStatus == SecretRevealInsertStatus.Inserted)
                return handle;

            // Digest collision: loop around with a freshly generated handle.
        }

        var collisionFailure = new InvalidOperationException("Unable to allocate a secret reveal handle.");
        await AuditAsync(AuditAction.Issue, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
            securityContext.TargetId, "Secret reveal handle allocation failed.", cancellationToken);
        throw collisionFailure;
    }

    private async Task ThrowMissingTargetIdAsync(string targetId, CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.ValidationFailed,
            targetId, "Secret reveal target is invalid.", cancellationToken);
        throw new ArgumentException("A non-empty target ID is required.", nameof(targetId));
    }

    private async Task ThrowMissingPlaintextAsync(
        string normalizedTarget,
        string paramName,
        CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.ValidationFailed,
            normalizedTarget, "Secret reveal payload is invalid.", cancellationToken);
        throw new ArgumentException("A non-empty plaintext value is required.", paramName);
    }

    private async Task ThrowUnauthenticatedSubjectAsync(string normalizedTarget, CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.WrongContext,
            normalizedTarget, "Secret reveal issuance requires an authenticated subject.", cancellationToken);
        throw new InvalidOperationException("An authenticated subject is required to issue a secret reveal.");
    }

    public async Task<SecretRevealConsumeResult> ConsumeAsync(
        SecretRevealTarget target,
        SecretRevealHandle handle,
        CancellationToken cancellationToken = default)
    {
        if (!TryBuildConsumeContext(target, handle, out string? auditTarget, out SecretSecurityContext? securityContext,
                out byte[] digest))
            return await _audit.AuditDeniedAsync(
                AuditAction.Consume, AuditReasonCode.WrongContext, auditTarget, auditTarget,
                "Secret reveal is unavailable.", SecretRevealConsumeResult.Unavailable(), cancellationToken);

        SecretRevealLookup lookup = await ConsumeFromStoreAsync(digest, securityContext!, cancellationToken);
        if (lookup.Status != SecretRevealLookupStatus.Revealed)
            return await _audit.AuditDeniedAsync(
                AuditAction.Consume, MapUnavailableReason(lookup.Status), auditTarget, auditTarget,
                "Secret reveal is unavailable.", SecretRevealConsumeResult.Unavailable(), cancellationToken);

        return await UnprotectConsumedPayloadAsync(securityContext!, lookup.ProtectedPayload!, cancellationToken);
    }

    private bool TryBuildConsumeContext(
        SecretRevealTarget target,
        SecretRevealHandle handle,
        out string? auditTarget,
        out SecretSecurityContext? securityContext,
        out byte[] digest)
    {
        string normalizedTarget = NormalizeTarget(target.TargetId);
        auditTarget = string.IsNullOrWhiteSpace(normalizedTarget) ? null : normalizedTarget;
        UserId actorSubjectId = ResolveActorSubjectId();
        if (!Enum.IsDefined(target.Purpose)
            || normalizedTarget.Length == 0
            || actorSubjectId.IsEmpty
            || !TryDigestHandle(handle.Value, out digest))
        {
            securityContext = null;
            digest = [];
            return false;
        }

        securityContext = SecretSecurityContext.Create(actorSubjectId, target.Purpose, normalizedTarget);
        return true;
    }

    private async Task<SecretRevealLookup> ConsumeFromStoreAsync(
        byte[] digest,
        SecretSecurityContext securityContext,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _store.ConsumeAsync(
                digest, securityContext, _timeProvider.GetUtcNow(), cancellationToken);
        }
        catch (Exception ex)
        {
            await AuditAsync(AuditAction.Consume, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                securityContext.TargetId, $"Secret reveal consumption failed ({ex.GetType().Name}).",
                cancellationToken);
            throw;
        }
    }

    private static AuditReasonCode MapUnavailableReason(SecretRevealLookupStatus status) =>
        status switch
        {
            SecretRevealLookupStatus.WrongContext => AuditReasonCode.WrongContext,
            SecretRevealLookupStatus.Expired => AuditReasonCode.Expired,
            _ => AuditReasonCode.NotFound
        };

    private async Task<SecretRevealConsumeResult> UnprotectConsumedPayloadAsync(
        SecretSecurityContext securityContext,
        string protectedPayload,
        CancellationToken cancellationToken)
    {
        try
        {
            string plaintext = BindingProtector(
                securityContext.ActorSubjectId.Value, securityContext.Purpose, securityContext.TargetId)
                .Unprotect(protectedPayload);
            await AuditAsync(AuditAction.Consume, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                securityContext.TargetId, $"Consumed {securityContext.Purpose} secret reveal.", cancellationToken);
            return SecretRevealConsumeResult.Revealed(plaintext);
        }
        catch (CryptographicException)
        {
            _logger.LogWarning(
                "A consumed secret reveal payload could not be unprotected for target {TargetId}.",
                securityContext.TargetId);
            await AuditAsync(AuditAction.Consume, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                securityContext.TargetId, "Consumed secret reveal payload could not be unprotected.",
                cancellationToken);
            return SecretRevealConsumeResult.Unavailable();
        }
    }

    private async Task TryCleanupExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await _store.CleanupExpiredAsync(now, CleanupBatchSize, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Expired secret reveal cleanup failed; issuance remains committed.");
        }
    }

    private IDataProtector BindingProtector(
        string actorSubjectId,
        SecretRevealPurpose purpose,
        string targetId) =>
        _protector.CreateProtector(actorSubjectId, purpose.ToString(), targetId);

    private UserId ResolveActorSubjectId() =>
        UserId.Create(AuditActorResolver.Resolve(_httpContextAccessor.HttpContext?.User).SubjectId.Trim());

    private static string NormalizeTarget(string? targetId) => targetId?.Trim() ?? string.Empty;

    private static void ValidatePurpose(SecretRevealPurpose purpose)
    {
        if (!Enum.IsDefined(purpose))
            throw new ArgumentOutOfRangeException(nameof(purpose));
    }

    private static (string Handle, byte[] Digest) CreateHandle()
    {
        Span<byte> rawHandle = stackalloc byte[HandleByteLength];
        RandomNumberGenerator.Fill(rawHandle);
        string handle = Base64Url.EncodeToString(rawHandle);
        byte[] digest = SHA256.HashData(rawHandle);
        CryptographicOperations.ZeroMemory(rawHandle);
        return (handle, digest);
    }

    private static bool TryDigestHandle(string? handle, out byte[] digest)
    {
        digest = [];
        if (string.IsNullOrWhiteSpace(handle) || handle.Length != Base64Url.GetEncodedLength(HandleByteLength))
            return false;

        Span<byte> rawHandle = stackalloc byte[HandleByteLength];
        if (Base64Url.DecodeFromChars(handle.AsSpan(), rawHandle, out int charsConsumed, out int bytesWritten) != OperationStatus.Done ||
            charsConsumed != handle.Length ||
            bytesWritten != HandleByteLength)
            return false;

        digest = SHA256.HashData(rawHandle);
        return true;
    }

    private Task AuditAsync(
        AuditAction action,
        AuditOutcome outcome,
        AuditReasonCode reasonCode,
        string targetId,
        string details,
        CancellationToken cancellationToken) =>
        _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.SecretReveal,
            action,
            outcome,
            reasonCode,
            string.IsNullOrWhiteSpace(targetId) ? null : targetId,
            string.IsNullOrWhiteSpace(targetId) ? null : targetId,
            Details: details), cancellationToken);
}