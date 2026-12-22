using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Users;

public sealed class UserMutationFailureTests
{
    private static readonly UserId Target = UserId.Create("target");
    private readonly Mock<IIdentityUserAdministrationStore> _store = new(MockBehavior.Strict);
    private readonly Mock<IAuditWriter> _audit = new();
    private readonly UserDetailsService _service;

    public UserMutationFailureTests()
    {
        // These failures must short-circuit before the grants database is accessed.
        _service = new UserDetailsService(_store.Object, null!,
            new ReservedClaimTypePolicy(Options.Create(new IdentityOptions())),
            Mock.Of<IBackChannelLogoutService>(), _audit.Object, new HttpContextAccessor());
    }

    [Theory]
    [InlineData(RoleRemovalStatus.UserNotFound, "User not found.")]
    [InlineData(RoleRemovalStatus.RoleNotFound, "Role not found.")]
    [InlineData(RoleRemovalStatus.SelfDemotionBlocked, "cannot remove your own")]
    [InlineData(RoleRemovalStatus.LastProtectedMemberBlocked, "last SysAdmin")]
    [InlineData(RoleRemovalStatus.ValidationFailed, "Store rejected role")]
    public async Task Should_BeAudited_When_RemoveRoleWithDeniedOutcome(RoleRemovalStatus status, string message)
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "SysAdmin", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(status, "Alice", false, "Store rejected role"));
        var result = await _service.RemoveRoleAsync(Target, "SysAdmin");
        Assert.False(result.Success);
        Assert.Contains(message, result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_NotDuplicateFailedAudit_When_PostRemovalRevokeUserAccessThrows()
    {
        var failure = new IOException("stamp rotation failed");
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, "Alice", true, null));
        _store.Setup(s => s.RotateSecurityStampAsync(new UserActionContext(Target, null), default))
            .ThrowsAsync(failure);

        IOException thrown = await Assert.ThrowsAsync<IOException>(() => _service.RemoveRoleAsync(Target, "Reader"));

        Assert.Same(failure, thrown);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Succeeded);
        VerifyAudit(AuditAction.RevokeUserAccess, AuditOutcome.Failed);
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.RemoveRole && e.Outcome == AuditOutcome.Failed),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_PreserveError_When_ClaimRejectedByStore()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", "Claim rejected"));
        var result = await _service.AddClaimAsync(Target, claim);
        Assert.False(result.Success);
        Assert.Equal("Claim rejected", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsClaimWithoutMessage()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsRoleRemovalWithoutMessage()
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, "Alice", false, null));

        RoleChangeResult result = await _service.RemoveRoleAsync(Target, "Reader");

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData("", "val", "Claim type is required.")]
    [InlineData("dept", "   ", "Claim value is required.")]
    [InlineData("role", "SysAdmin", "reserved claim type")]
    public async Task Should_AuditDeniedWithoutCallingStore_When_AddClaimInputInvalid(
        string claimType,
        string claimValue,
        string expectedMessage)
    {
        ClaimChangeResult result = await _service.AddClaimAsync(Target, new UserClaim(claimType, claimValue));

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ClaimMutationStatus.AlreadyExists, "already assigned")]
    [InlineData(ClaimMutationStatus.UserNotFound, "User not found.")]
    public async Task Should_AuditDenied_When_AddClaimStoreDenies(ClaimMutationStatus status, string expectedMessage)
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(status, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_BeAuditedAndRethrown_When_StoreFailure(bool revoke)
    {
        var failure = new IOException();
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.RotateSecurityStampAsync(context, default)).ThrowsAsync(failure);
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default)).ThrowsAsync(failure);
        var thrown = await Assert.ThrowsAsync<IOException>(async () =>
        {
            if (revoke) await _service.RevokeUserAccessAsync(context);
            else await _service.RemoveRoleAsync(Target, "Reader");
        });
        Assert.Same(failure, thrown);
        VerifyAudit(revoke ? AuditAction.RevokeUserAccess : AuditAction.RemoveRole, AuditOutcome.Failed);
    }

    private void VerifyAudit(AuditAction action, AuditOutcome outcome) =>
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e => e.Action == action && e.Outcome == outcome &&
            e.TargetId == Target.Value), It.IsAny<CancellationToken>()), Times.Once);
}
