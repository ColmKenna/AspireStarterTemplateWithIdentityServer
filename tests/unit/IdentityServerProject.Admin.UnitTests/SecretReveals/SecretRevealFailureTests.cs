using System.Security.Claims;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.SecretReveals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.SecretReveals;

public class SecretRevealFailureTests
{
    private static readonly SecretRevealTarget Target = new(SecretRevealPurpose.ClientSecretGenerated, "client");
    private readonly Mock<ISecretRevealStore> _store = new();
    private readonly Mock<IAuditWriter> _audit = new();
    private readonly Mock<ILogger<SecretRevealService>> _logger = new();
    private readonly SecretRevealService _service;

    public SecretRevealFailureTests()
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "actor")], "test"))
        };
        _service = new SecretRevealService(_store.Object, new EphemeralDataProtectionProvider(),
            new HttpContextAccessor { HttpContext = context }, TimeProvider.System, _audit.Object, _logger.Object);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Should_RetryWithNewDigestsUpToThreeAttempts_When_DigestCollisions(int collisions)
    {
        var digests = new List<string>();
        _store.Setup(s => s.TryInsertAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(), It.IsAny<string>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .Returns((byte[] digest, SecretSecurityContext _, string _, DateTimeOffset _, DateTimeOffset _, CancellationToken _) =>
            {
                digests.Add(Convert.ToHexString(digest));
                return Task.FromResult(digests.Count <= collisions
                    ? SecretRevealInsertStatus.DigestCollision : SecretRevealInsertStatus.Inserted);
            });

        if (collisions == 3)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => _service.IssueAsync(Target, "value"));
            VerifyFailure(AuditAction.Issue);
        }
        else
        {
            var ticket = await _service.IssueAsync(Target, "value");
            Assert.False(string.IsNullOrEmpty(ticket.Handle.Value));
        }
        Assert.Equal(Math.Min(3, collisions + 1), digests.Count);
        Assert.Distinct(digests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_BeAuditedAndRethrown_When_StoreException(bool issue)
    {
        var failure = new IOException();
        _store.Setup(s => s.TryInsertAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        _store.Setup(s => s.ConsumeAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        var thrown = await Assert.ThrowsAsync<IOException>(async () =>
        {
            if (issue) await _service.IssueAsync(Target, "value");
            else await _service.ConsumeAsync(Target, SecretRevealHandle.Create(new string('A', 43)));
        });
        Assert.Same(failure, thrown);
        VerifyFailure(issue ? AuditAction.Issue : AuditAction.Consume);
    }

    [Fact]
    public async Task Should_LogWarningAndReturnTicket_When_CleanupFailure()
    {
        _store.Setup(s => s.CleanupExpiredAsync(It.IsAny<DateTimeOffset>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());
        var ticket = await _service.IssueAsync(Target, "value");
        Assert.False(string.IsNullOrEmpty(ticket.Handle.Value));
        Assert.Contains(_logger.Invocations, call => call.Method.Name == "Log" && Equals(call.Arguments[0], LogLevel.Warning));
    }

    [Fact]
    public async Task Should_RejectIssueBeforePersistence_When_InvalidPurpose()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            _service.IssueAsync(new SecretRevealTarget((SecretRevealPurpose)999, "client"), "value"));
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64url!")]
    [InlineData("AQID")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Should_NotReachStore_When_InvalidHandle(string handle)
    {
        var result = await _service.ConsumeAsync(Target, SecretRevealHandle.Create(handle));
        Assert.Equal(SecretRevealConsumeStatus.Unavailable, result.Status);
        _store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_AuditDeniedAndThrow_When_IssueWithBlankTargetId()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _service.IssueAsync(new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "   "), "secret"));

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.Issue &&
            e.Outcome == AuditOutcome.Denied &&
            e.ReasonCode == AuditReasonCode.ValidationFailed),
            It.IsAny<CancellationToken>()), Times.Once);
        _store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_AuditDeniedAndThrow_When_IssueWithEmptyPlaintext()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(Target, string.Empty));

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.Issue &&
            e.Outcome == AuditOutcome.Denied &&
            e.ReasonCode == AuditReasonCode.ValidationFailed),
            It.IsAny<CancellationToken>()), Times.Once);
        _store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_AuditDeniedAndThrow_When_IssueWithoutAuthenticatedSubject()
    {
        var anonymousService = new SecretRevealService(_store.Object, new EphemeralDataProtectionProvider(),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext() }, TimeProvider.System, _audit.Object, _logger.Object);

        await Assert.ThrowsAsync<InvalidOperationException>(() => anonymousService.IssueAsync(Target, "secret"));

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.Issue &&
            e.Outcome == AuditOutcome.Denied &&
            e.ReasonCode == AuditReasonCode.WrongContext),
            It.IsAny<CancellationToken>()), Times.Once);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(SecretRevealLookupStatus.WrongContext, "WrongContext")]
    [InlineData(SecretRevealLookupStatus.Expired, "Expired")]
    [InlineData(SecretRevealLookupStatus.NotFound, "NotFound")]
    public async Task Should_AuditMappedReasonAndReturnUnavailable_When_ConsumeLookupUnavailable(
        SecretRevealLookupStatus lookupStatus,
        string expectedReasonCode)
    {
        _store.Setup(s => s.ConsumeAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretRevealLookup(lookupStatus, null));

        SecretRevealConsumeResult result = await _service.ConsumeAsync(
            Target, SecretRevealHandle.Create(new string('A', 43)));

        Assert.Equal(SecretRevealConsumeStatus.Unavailable, result.Status);
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.Consume &&
            e.Outcome == AuditOutcome.Denied &&
            e.ReasonCode.Value == expectedReasonCode),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_LogWarningAuditFailureAndReturnUnavailable_When_UnprotectThrowsCryptographicException()
    {
        _store.Setup(s => s.ConsumeAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(),
                It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretRevealLookup(SecretRevealLookupStatus.Revealed, "corrupted-ciphertext"));

        SecretRevealConsumeResult result = await _service.ConsumeAsync(
            Target, SecretRevealHandle.Create(new string('A', 43)));

        Assert.Equal(SecretRevealConsumeStatus.Unavailable, result.Status);
        VerifyFailure(AuditAction.Consume);
        Assert.Contains(_logger.Invocations,
            call => call.Method.Name == "Log" && Equals(call.Arguments[0], LogLevel.Warning));
    }

    [Fact]
    public async Task Should_AuditTrimmedTargetIdAndTargetName_When_StoreThrowsDuringIssueOrConsume()
    {
        var untrimmedTarget = new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "  client-trimmed  ");
        var failure = new IOException();
        _store.Setup(s => s.TryInsertAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(), It.IsAny<string>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);
        _store.Setup(s => s.ConsumeAsync(It.IsAny<byte[]>(), It.IsAny<SecretSecurityContext>(),
            It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>())).ThrowsAsync(failure);

        await Assert.ThrowsAsync<IOException>(() => _service.IssueAsync(untrimmedTarget, "value"));
        await Assert.ThrowsAsync<IOException>(() =>
            _service.ConsumeAsync(untrimmedTarget, SecretRevealHandle.Create(new string('A', 43))));

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.SecretReveal &&
                e.Action == AuditAction.Issue &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.PersistenceFailure &&
                e.TargetId == "client-trimmed" &&
                e.TargetName == "client-trimmed" &&
                e.Details == "Secret reveal issuance failed (IOException)."),
            It.IsAny<CancellationToken>()), Times.Once);

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.SecretReveal &&
                e.Action == AuditAction.Consume &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.PersistenceFailure &&
                e.TargetId == "client-trimmed" &&
                e.TargetName == "client-trimmed" &&
                e.Details == "Secret reveal consumption failed (IOException)."),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_AuditNullTarget_When_IssueTargetIdIsWhitespace()
    {
        var missingTarget = new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "   ");

        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(missingTarget, "value"));

        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.SecretReveal &&
                e.Action == AuditAction.Issue &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.ValidationFailed &&
                e.TargetId == null &&
                e.TargetName == null &&
                e.Details == "Secret reveal target is invalid."),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private void VerifyFailure(AuditAction action) =>
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e => e.Action == action &&
            e.Outcome == AuditOutcome.Failed && e.ReasonCode == AuditReasonCode.PersistenceFailure),
            It.IsAny<CancellationToken>()), Times.Once);
}
