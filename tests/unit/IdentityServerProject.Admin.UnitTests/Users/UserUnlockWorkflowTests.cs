using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Users;

public sealed class UserUnlockWorkflowTests
{
    private static readonly UserId Target = UserId.Create("user-42");
    private readonly Mock<IIdentityUserAdministrationStore> _store = new(MockBehavior.Strict);
    private readonly Mock<IAuditWriter> _auditWriter = new();

    [Fact]
    public async Task Should_AuditDeniedNotFound_When_StoreReturnsNotFound()
    {
        _store.Setup(s => s.UnlockUserAsync(Target, default))
            .ReturnsAsync(new UserUnlockOutcome(UserUnlockResult.NotFound, Target.Value));

        UserUnlockResult result = await UserUnlockWorkflow.UnlockAsync(
            _store.Object, new CategoryAuditHelper(_auditWriter.Object, AuditCategory.User), Target, default);

        Assert.Equal(UserUnlockStatus.NotFound, result.Status);
        _auditWriter.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.User &&
                e.Action == AuditAction.Unlock &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.NotFound &&
                e.TargetId == Target.Value &&
                e.TargetName == Target.Value &&
                e.Details == "User not found."),
            default), Times.Once);
    }

    [Fact]
    public async Task Should_AuditDeniedValidationFailed_When_StoreReturnsFailed()
    {
        var expected = new UserUnlockResult(UserUnlockStatus.Failed, ["Lockout reset failed.", "Concurrency error."]);
        _store.Setup(s => s.UnlockUserAsync(Target, default))
            .ReturnsAsync(new UserUnlockOutcome(expected, "alice@example.com"));

        UserUnlockResult result = await UserUnlockWorkflow.UnlockAsync(
            _store.Object, new CategoryAuditHelper(_auditWriter.Object, AuditCategory.User), Target, default);

        Assert.Same(expected, result);
        _auditWriter.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.User &&
                e.Action == AuditAction.Unlock &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.ValidationFailed &&
                e.TargetId == Target.Value &&
                e.TargetName == "alice@example.com" &&
                e.Details == "Lockout reset failed. Concurrency error."),
            default), Times.Once);
    }

    [Fact]
    public async Task Should_AuditSucceeded_When_StoreReturnsSucceeded()
    {
        _store.Setup(s => s.UnlockUserAsync(Target, default))
            .ReturnsAsync(new UserUnlockOutcome(UserUnlockResult.Succeeded, "alice@example.com"));

        UserUnlockResult result = await UserUnlockWorkflow.UnlockAsync(
            _store.Object, new CategoryAuditHelper(_auditWriter.Object, AuditCategory.User), Target, default);

        Assert.Equal(UserUnlockStatus.Succeeded, result.Status);
        _auditWriter.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.User &&
                e.Action == AuditAction.Unlock &&
                e.Outcome == AuditOutcome.Succeeded &&
                e.ReasonCode == AuditReasonCode.Succeeded &&
                e.TargetId == Target.Value &&
                e.TargetName == "alice@example.com" &&
                e.Details == "Unlocked user 'alice@example.com'"),
            default), Times.Once);
    }

    [Fact]
    public async Task Should_AuditFailedAndRethrow_When_StoreThrows()
    {
        var failure = new InvalidOperationException("Database unavailable");
        _store.Setup(s => s.UnlockUserAsync(Target, default)).ThrowsAsync(failure);

        InvalidOperationException thrown = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            UserUnlockWorkflow.UnlockAsync(
                _store.Object, new CategoryAuditHelper(_auditWriter.Object, AuditCategory.User), Target, default));

        Assert.Same(failure, thrown);
        _auditWriter.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.User &&
                e.Action == AuditAction.Unlock &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.PersistenceFailure &&
                e.TargetId == Target.Value &&
                e.TargetName == Target.Value &&
                e.Details == "Unexpected error (InvalidOperationException)"),
            default), Times.Once);
    }
}
