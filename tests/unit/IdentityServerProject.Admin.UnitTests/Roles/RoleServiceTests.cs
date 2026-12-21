using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;

namespace IdentityServerProject.Admin.UnitTests.Roles;

public class RoleServiceTests : IDisposable
{
    private readonly Mock<IAuditWriter> _auditWriterMock = new();
    private readonly Mock<IBackChannelLogoutService> _backChannelLogoutMock = new();
    private readonly SqliteConnection _connection;
    private readonly PersistedGrantDbContext _persistedGrantDbContext;
    private readonly ServiceProvider _serviceProvider;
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

        _serviceProvider = new ServiceCollection()
            .AddSingleton(_backChannelLogoutMock.Object)
            .BuildServiceProvider();

        _sut = new RoleService(
            _storeMock.Object,
            _persistedGrantDbContext,
            _serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            _auditWriterMock.Object);
    }

    public void Dispose()
    {
        _serviceProvider.Dispose();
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
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "Auditor", []));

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
            .ReturnsAsync((RoleDeleteOutcome.ProtectedRoleBlocked, "SysAdmin", []));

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
            .ReturnsAsync((RoleDeleteOutcome.RoleNotFound, "missing-id", []));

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
            .ReturnsAsync((RoleDeleteOutcome.ValidationFailed, "bad-role", []));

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

    [Fact]
    public async Task Should_DispatchBackChannelLogoutsConcurrentlyWithinMaxConcurrencyUsingIsolatedScopes_When_DeleteRoleWithManyAffectedUsers()
    {
        const int maxConcurrency = 3;
        const int userCount = 9;
        UserId[] affectedUsers = Enumerable.Range(1, userCount)
            .Select(i => UserId.Create($"user-{i}"))
            .ToArray();

        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-parallel"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "ParallelRole", affectedUsers));

        int inFlight = 0;
        int maxObservedConcurrency = 0;
        var allSlotsFilled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var distinctServiceInstances = new ConcurrentDictionary<object, byte>();
        var notifiedSubjects = new ConcurrentBag<string>();

        using ServiceProvider provider = new ServiceCollection()
            .AddScoped<IBackChannelLogoutService>(_ => new DelegateBackChannelLogoutService(async (self, ctx, ct) =>
            {
                distinctServiceInstances.TryAdd(self, 0);
                notifiedSubjects.Add(ctx.SubjectId!);

                int current = Interlocked.Increment(ref inFlight);
                UpdateMax(ref maxObservedConcurrency, current);

                if (current == maxConcurrency)
                    allSlotsFilled.TrySetResult();

                try
                {
                    await allSlotsFilled.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            }))
            .BuildServiceProvider();

        var policy = new BackChannelLogoutPolicy(
            requireHttps: true,
            allowLoopback: false,
            maxConcurrency: maxConcurrency);

        var sut = new RoleService(
            _storeMock.Object,
            _persistedGrantDbContext,
            provider.GetRequiredService<IServiceScopeFactory>(),
            _auditWriterMock.Object,
            policy);

        AdminMutationResult result = await sut.DeleteRoleAsync(RoleId.Create("role-parallel"));

        Assert.True(result.Succeeded);
        Assert.True(allSlotsFilled.Task.IsCompletedSuccessfully, "Expected concurrent logout calls to overlap in flight.");
        Assert.Equal(maxConcurrency, maxObservedConcurrency);
        Assert.Equal(userCount, distinctServiceInstances.Count);
        Assert.Equal(
            affectedUsers.Select(u => u.Value).OrderBy(v => v),
            notifiedSubjects.OrderBy(v => v));
    }

    [Fact]
    public async Task Should_CompleteFasterThanSerialDispatch_When_BackChannelLogoutHasSimulatedLatency()
    {
        const int maxConcurrency = 4;
        const int userCount = 8;
        const int simulatedLatencyMs = 100;
        UserId[] affectedUsers = Enumerable.Range(1, userCount)
            .Select(i => UserId.Create($"timed-user-{i}"))
            .ToArray();

        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-warmup"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "WarmupRole", new[] { UserId.Create("warmup-user") }));
        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-timed"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "TimedRole", affectedUsers));

        // Warm up EF Core query compilation and JIT so wall-clock measurements reflect logout dispatch.
        await _sut.DeleteRoleAsync(RoleId.Create("role-warmup"));

        async Task<(TimeSpan Elapsed, int MaxObservedConcurrency, int NotifiedCount)> MeasureDispatchAsync(int concurrency)
        {
            int inFlight = 0;
            int maxObserved = 0;
            var notifiedSubjects = new ConcurrentBag<string>();

            using ServiceProvider provider = new ServiceCollection()
                .AddScoped<IBackChannelLogoutService>(_ => new DelegateBackChannelLogoutService(async (_, ctx, ct) =>
                {
                    int current = Interlocked.Increment(ref inFlight);
                    UpdateMax(ref maxObserved, current);
                    try
                    {
                        await Task.Delay(simulatedLatencyMs, ct);
                        notifiedSubjects.Add(ctx.SubjectId!);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref inFlight);
                    }
                }))
                .BuildServiceProvider();

            var policy = new BackChannelLogoutPolicy(
                requireHttps: true,
                allowLoopback: false,
                maxConcurrency: concurrency);

            var sut = new RoleService(
                _storeMock.Object,
                _persistedGrantDbContext,
                provider.GetRequiredService<IServiceScopeFactory>(),
                _auditWriterMock.Object,
                policy);

            var stopwatch = Stopwatch.StartNew();
            AdminMutationResult result = await sut.DeleteRoleAsync(RoleId.Create("role-timed"));
            stopwatch.Stop();

            Assert.True(result.Succeeded);
            return (stopwatch.Elapsed, maxObserved, notifiedSubjects.Count);
        }

        (TimeSpan serialElapsed, int serialMaxConcurrency, int serialNotified) = await MeasureDispatchAsync(1);
        (TimeSpan parallelElapsed, int parallelMaxConcurrency, int parallelNotified) = await MeasureDispatchAsync(maxConcurrency);

        Assert.Equal(userCount, serialNotified);
        Assert.Equal(1, serialMaxConcurrency);

        Assert.Equal(userCount, parallelNotified);
        Assert.InRange(parallelMaxConcurrency, 2, maxConcurrency);

        // Serial dispatch for 8 users * 100ms takes >= 800ms; MaxConcurrency=4 completes in ~2 waves (~200ms).
        Assert.True(
            parallelElapsed < serialElapsed / 2,
            $"Expected bounded parallel dispatch (MaxConcurrency={maxConcurrency}) to be at least 2x faster than serial dispatch, but parallel took {parallelElapsed.TotalMilliseconds:F0}ms vs serial {serialElapsed.TotalMilliseconds:F0}ms.");
    }

    [Fact]
    public async Task Should_PreserveHttpContextAttributionOnFailureAudits_When_ParallelBackChannelLogoutsFail()
    {
        const int maxConcurrency = 3;
        UserId[] affectedUsers = Enumerable.Range(1, 6)
            .Select(i => UserId.Create($"failing-user-{i}"))
            .ToArray();

        _storeMock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-audit"), "SysAdmin", It.IsAny<CancellationToken>()))
            .ReturnsAsync((RoleDeleteOutcome.Succeeded, "AuditRole", affectedUsers));

        var recordedAudits = new ConcurrentBag<AuditLogRecord>();
        var auditStoreMock = new Mock<IAdminAuditStore>();
        auditStoreMock
            .Setup(s => s.WriteAsync(It.IsAny<AuditLogRecord>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogRecord, CancellationToken>((record, _) => recordedAudits.Add(record))
            .Returns(Task.CompletedTask);

        using ServiceProvider provider = new ServiceCollection()
            .AddSingleton(auditStoreMock.Object)
            .AddScoped<IBackChannelLogoutService>(_ => new DelegateBackChannelLogoutService(async (_, ctx, ct) =>
            {
                await Task.Delay(10, ct);
                if (ctx.SubjectId!.EndsWith("1", StringComparison.Ordinal))
                    throw new TaskCanceledException("Simulated HttpClient timeout");

                throw new HttpRequestException("Simulated relying party failure");
            }))
            .BuildServiceProvider();

        var httpContext = new DefaultHttpContext
        {
            TraceIdentifier = "trace-role-delete-parallel",
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "admin-42"),
                new Claim(ClaimTypes.Name, "Alice Admin")
            ], "TestAuth"))
        };
        httpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.10");

        var httpContextAccessor = new HttpContextAccessor { HttpContext = httpContext };
        var auditWriter = new AuditWriter(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuditWriter>.Instance,
            httpContextAccessor,
            TimeProvider.System);

        var policy = new BackChannelLogoutPolicy(
            requireHttps: true,
            allowLoopback: false,
            maxConcurrency: maxConcurrency);

        var sut = new RoleService(
            _storeMock.Object,
            _persistedGrantDbContext,
            provider.GetRequiredService<IServiceScopeFactory>(),
            auditWriter,
            policy);

        AdminMutationResult result = await sut.DeleteRoleAsync(RoleId.Create("role-audit"));

        Assert.True(result.Succeeded);

        List<AuditLogRecord> failureAudits = recordedAudits
            .Where(r => r.Action == AuditAction.SendBackChannelLogout)
            .ToList();

        Assert.Equal(affectedUsers.Length, failureAudits.Count);
        foreach (AuditLogRecord audit in failureAudits)
        {
            Assert.Equal(AuditCategory.User, audit.Category);
            Assert.Equal(AuditOutcome.Failed, audit.Outcome);
            Assert.Equal(AuditReasonCode.NotificationFailure, audit.ReasonCode);
            Assert.Equal(UserId.Create("admin-42"), audit.ActorSubjectId);
            Assert.Equal("Alice Admin", audit.ActorName);
            Assert.Equal("trace-role-delete-parallel", audit.CorrelationId);
            Assert.Equal("198.51.100.10", audit.IpAddress);
        }
    }

    private static void UpdateMax(ref int target, int value)
    {
        int initial;
        do
        {
            initial = Volatile.Read(ref target);
            if (value <= initial)
                return;
        } while (Interlocked.CompareExchange(ref target, value, initial) != initial);
    }

    private sealed class DelegateBackChannelLogoutService(
        Func<DelegateBackChannelLogoutService, LogoutNotificationContext, CancellationToken, Task> handler)
        : IBackChannelLogoutService
    {
        public Task SendLogoutNotificationsAsync(
            LogoutNotificationContext notificationContext,
            CancellationToken cancellationToken = default) =>
            handler(this, notificationContext, cancellationToken);
    }
}