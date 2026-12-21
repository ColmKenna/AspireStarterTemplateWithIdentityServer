using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;

namespace IdentityServerProject.Admin.UnitTests.Roles;

public class RoleServiceTests : IDisposable
{
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IBackChannelLogoutService> _backChannelLogoutMock = new();
    private readonly SqliteConnection _connection;
    private readonly PersistedGrantDbContext _persistedGrantDbContext;
    private readonly Mock<IRoleAdministrationStore> _storeMock = new();
    private readonly RoleService _sut;

    public RoleServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        DbContextOptions<PersistedGrantDbContext> options = new DbContextOptionsBuilder<PersistedGrantDbContext>()
            .UseSqlite(_connection)
            .Options;

        _persistedGrantDbContext = new PersistedGrantDbContext(options)
        {
            StoreOptions = new OperationalStoreOptions()
        };
        _persistedGrantDbContext.Database.EnsureCreated();

        _sut = new RoleService(
            _storeMock.Object,
            _persistedGrantDbContext,
            _backChannelLogoutMock.Object,
            _auditWriterMock.Object);
    }

    public void Dispose()
    {
        _persistedGrantDbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Should_WriteSucceededAudit_When_CreateRoleWithSuccessfulCreation()
    {
        var input = new RoleCreateInputModel { Name = "Manager" };
        _storeMock.Setup(s => s.CreateRoleAsync(input, It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleCreateOutcome.Succeeded, RoleId.Create("role-123"), null));

        RoleCreateResult result = await _sut.CreateRoleAsync(input);

        Assert.True(result.Success);
        Assert.Equal(RoleId.Create("role-123"), result.RoleId);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Create &&
                e.Outcome == AuditOutcome.Succeeded &&
                e.ReasonCode == AuditReasonCode.Succeeded &&
                e.TargetId == "role-123" &&
                e.TargetName == "Manager"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteDeniedAudit_When_CreateRoleWithNameCollision()
    {
        var input = new RoleCreateInputModel { Name = "SysAdmin" };
        _storeMock.Setup(s => s.CreateRoleAsync(input, It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleCreateOutcome.NameCollision, null, null));

        RoleCreateResult result = await _sut.CreateRoleAsync(input);

        Assert.False(result.Success);
        Assert.Contains("already exists", result.ErrorMessage);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Create &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.NameCollision &&
                e.TargetName == "SysAdmin"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteDeniedAudit_When_CreateRoleWithValidationFailed()
    {
        var input = new RoleCreateInputModel { Name = "BadRole" };
        _storeMock.Setup(s => s.CreateRoleAsync(input, It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleCreateOutcome.ValidationFailed, null, "Invalid role name"));

        RoleCreateResult result = await _sut.CreateRoleAsync(input);

        Assert.False(result.Success);
        Assert.Equal("Invalid role name", result.ErrorMessage);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Create &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.ValidationFailed &&
                e.TargetName == "BadRole"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteFailedAuditAndRethrows_When_CreateRoleWithException()
    {
        var input = new RoleCreateInputModel { Name = "ExceptionRole" };
        _storeMock.Setup(s => s.CreateRoleAsync(input, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DB failed"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.CreateRoleAsync(input));

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Create &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.PersistenceFailure &&
                e.TargetName == "ExceptionRole"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteSucceededAudit_When_DeleteRoleWithSuccessfulDeletion()
    {
        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-1"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "Auditor", Array.Empty<UserId>()));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("role-1"));

        Assert.True(result.Succeeded);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Delete &&
                e.Outcome == AuditOutcome.Succeeded &&
                e.ReasonCode == AuditReasonCode.Succeeded &&
                e.TargetId == "role-1" &&
                e.TargetName == "Auditor"),
            It.IsAny<CancellationToken>()), Times.Once);

        _backChannelLogoutMock.Verify(
            b => b.SendLogoutNotificationsAsync(It.IsAny<LogoutNotificationContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_DeletePersistedGrantsAndSendBackChannelLogout_When_DeleteRoleWithAffectedUsers()
    {
        UserId user1 = UserId.Create("user-1");
        UserId user2 = UserId.Create("user-2");
        UserId unaffected = UserId.Create("user-other");

        _persistedGrantDbContext.PersistedGrants.AddRange(
            new PersistedGrant
            {
                Key = "g1",
                Type = "refresh_token",
                SubjectId = user1.Value,
                ClientId = "client-a",
                CreationTime = DateTime.UtcNow,
                Data = "{}"
            },
            new PersistedGrant
            {
                Key = "g2",
                Type = "reference_token",
                SubjectId = user1.Value,
                ClientId = "client-b",
                CreationTime = DateTime.UtcNow,
                Data = "{}"
            },
            new PersistedGrant
            {
                Key = "g3",
                Type = "refresh_token",
                SubjectId = unaffected.Value,
                ClientId = "client-c",
                CreationTime = DateTime.UtcNow,
                Data = "{}"
            });
        await _persistedGrantDbContext.SaveChangesAsync();

        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-1"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "Auditor", new[] { user1, user2 }));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("role-1"));

        Assert.True(result.Succeeded);

        // Grants for affected users deleted; unaffected user's grant preserved
        Assert.False(await _persistedGrantDbContext.PersistedGrants.AsNoTracking().AnyAsync(g => g.SubjectId == user1.Value));
        Assert.True(await _persistedGrantDbContext.PersistedGrants.AsNoTracking().AnyAsync(g => g.SubjectId == unaffected.Value));

        _backChannelLogoutMock.Verify(b => b.SendLogoutNotificationsAsync(
            It.Is<LogoutNotificationContext>(ctx =>
                ctx.SubjectId == user1.Value &&
                ctx.ClientIds != null &&
                ctx.ClientIds.Contains("client-a") &&
                ctx.ClientIds.Contains("client-b")),
            It.IsAny<CancellationToken>()), Times.Once);

        _backChannelLogoutMock.Verify(b => b.SendLogoutNotificationsAsync(
            It.Is<LogoutNotificationContext>(ctx =>
                ctx.SubjectId == user2.Value &&
                ctx.ClientIds != null &&
                !ctx.ClientIds.Any()),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_AuditNotificationFailureAndContinueRemainingUsers_When_BackChannelLogoutThrows()
    {
        UserId user1 = UserId.Create("user-fail");
        UserId user2 = UserId.Create("user-ok");

        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-1"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "Auditor", new[] { user1, user2 }));

        _backChannelLogoutMock
            .Setup(b => b.SendLogoutNotificationsAsync(
                It.Is<LogoutNotificationContext>(c => c.SubjectId == user1.Value),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Client unreachable"));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("role-1"));

        Assert.True(result.Succeeded);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.User &&
                e.Action == AuditAction.SendBackChannelLogout &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.NotificationFailure &&
                e.TargetId == user1.Value),
            It.IsAny<CancellationToken>()), Times.Once);

        _backChannelLogoutMock.Verify(b => b.SendLogoutNotificationsAsync(
            It.Is<LogoutNotificationContext>(c => c.SubjectId == user2.Value),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteDeniedAudit_When_DeleteRoleWithProtectedRole()
    {
        _storeMock
            .Setup(s => s.DeleteRoleAsync(RoleId.Create("sysadmin-id"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.ProtectedRoleBlocked, "SysAdmin", Array.Empty<UserId>()));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("sysadmin-id"));

        Assert.False(result.Succeeded);
        Assert.Contains("protected role", result.ErrorMessage);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Delete &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.ProtectedResource &&
                e.TargetId == "sysadmin-id" &&
                e.TargetName == "SysAdmin"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteDeniedAudit_When_DeleteRoleWithNotFound()
    {
        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("missing-id"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.RoleNotFound, "missing-id", Array.Empty<UserId>()));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("missing-id"));

        Assert.False(result.Succeeded);
        Assert.Equal("Role not found.", result.ErrorMessage);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Delete &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.NotFound &&
                e.TargetId == "missing-id"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteDeniedAudit_When_DeleteRoleWithValidationFailed()
    {
        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("bad-id"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.ValidationFailed, "bad-role", Array.Empty<UserId>()));

        AdminMutationResult result = await _sut.DeleteRoleAsync(RoleId.Create("bad-id"));

        Assert.False(result.Succeeded);
        Assert.Equal("Failed to delete role.", result.ErrorMessage);

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Delete &&
                e.Outcome == AuditOutcome.Denied &&
                e.ReasonCode == AuditReasonCode.ValidationFailed &&
                e.TargetId == "bad-id" &&
                e.TargetName == "bad-role"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_WriteFailedAuditAndRethrows_When_DeleteRoleWithException()
    {
        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("ex-id"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("DB error"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => _sut.DeleteRoleAsync(RoleId.Create("ex-id")));

        _auditWriterMock.Verify(a => a.WriteAsync(
            It.Is<AdminAuditEvent>(e =>
                e.Category == AuditCategory.Role &&
                e.Action == AuditAction.Delete &&
                e.Outcome == AuditOutcome.Failed &&
                e.ReasonCode == AuditReasonCode.PersistenceFailure &&
                e.TargetId == "ex-id"),
            It.IsAny<CancellationToken>()), Times.Once);
    }
}