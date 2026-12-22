using System.Net;
using System.Security.Claims;
using Moq;
using IdentityServerProject.Services.AuditLogs;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.UnitTests.AuditLogs;

/// <summary>
///     Unit tests for <see cref="AuditWriter" /> constructed directly (not via <c>AdminWebFactory</c>)
///     so actor/time/persistence collaborators can be fully controlled.
/// </summary>
public class AuditWriterTests : IDisposable
{
    private readonly List<AuditLogRecord> _entries = [];
    private readonly RecordingLogger<AuditWriter> _logger = new();
    private readonly ServiceProvider _provider;

    public AuditWriterTests()
    {
        var store = new Mock<IAdminAuditStore>();
        store.Setup(s => s.WriteAsync(It.IsAny<AuditLogRecord>(), It.IsAny<CancellationToken>()))
            .Callback<AuditLogRecord, CancellationToken>((record, _) => _entries.Add(record))
            .Returns(Task.CompletedTask);
        _provider = new ServiceCollection().AddSingleton(store.Object).BuildServiceProvider();
    }

    public void Dispose() => _provider.Dispose();

    private AuditWriter CreateWriter(HttpContext? httpContext, TimeProvider? timeProvider = null)
    {
        var accessor = new HttpContextAccessorStub(httpContext);
        return new AuditWriter(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _logger,
            accessor,
            timeProvider ?? TimeProvider.System);
    }

    private static HttpContext MakeAuthenticatedHttpContext(string subjectId, string name, string? ip = "203.0.113.7")
    {
        var context = new DefaultHttpContext();
        context.TraceIdentifier = "trace-123";
        if (ip != null) context.Connection.RemoteIpAddress = IPAddress.Parse(ip);

        var identity = new ClaimsIdentity(new[]
        {
            new Claim(ClaimTypes.NameIdentifier, subjectId),
            new Claim(ClaimTypes.Name, name)
        }, "TestAuth");
        context.User = new ClaimsPrincipal(identity);
        return context;
    }

    [Fact]
    public async Task Should_EnrichActorSubjectIdAndName_When_WriteWithAuthenticatedActor()
    {
        HttpContext context = MakeAuthenticatedHttpContext("user-42", "alice@example.com");
        AuditWriter writer = CreateWriter(context);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal("user-42", entry.ActorSubjectId.Value);
        Assert.Equal("alice@example.com", entry.ActorName);
    }

    [Fact]
    public async Task Should_FallBackToSubClaim_When_WriteWithActorWithOnlySubClaim()
    {
        var context = new DefaultHttpContext();
        var identity = new ClaimsIdentity(new[] { new Claim("sub", "subject-from-sub-claim") }, "TestAuth");
        context.User = new ClaimsPrincipal(identity);
        AuditWriter writer = CreateWriter(context);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal("subject-from-sub-claim", entry.ActorSubjectId.Value);
    }

    [Fact]
    public async Task Should_NotThrowAndLeaveActorEmpty_When_WriteWithNoHttpContext()
    {
        AuditWriter writer = CreateWriter(null);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal(string.Empty, entry.ActorSubjectId.Value);
        Assert.Equal(string.Empty, entry.ActorName);
    }

    [Fact]
    public async Task Should_LeaveActorEmpty_When_WriteWithUnauthenticatedUser()
    {
        var context = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) };
        AuditWriter writer = CreateWriter(context);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal(string.Empty, entry.ActorSubjectId.Value);
    }

    [Fact]
    public async Task Should_EnrichCorrelationIdAndIpAddressFromHttpContext_When_Write()
    {
        HttpContext context = MakeAuthenticatedHttpContext("user-1", "bob@example.com", "198.51.100.5");
        AuditWriter writer = CreateWriter(context);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal("trace-123", entry.CorrelationId);
        Assert.Equal("198.51.100.5", entry.IpAddress);
    }

    [Fact]
    public async Task Should_UseInjectedTimeProviderForUtcTimestamp_When_Write()
    {
        var fixedInstant = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(fixedInstant);
        AuditWriter writer = CreateWriter(null, fakeTime);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal(fixedInstant.UtcDateTime, entry.Timestamp);
    }

    [Theory]
    [InlineData(AuditOutcome.Succeeded, true)]
    [InlineData(AuditOutcome.Denied, false)]
    [InlineData(AuditOutcome.Failed, false)]
    public async Task Should_DeriveIsSuccessFromOutcome_When_Write(AuditOutcome outcome, bool expectedIsSuccess)
    {
        AuditWriter writer = CreateWriter(null);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, outcome, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal(outcome, entry.Outcome);
        Assert.Equal(expectedIsSuccess, entry.IsSuccess);
    }

    [Fact]
    public async Task Should_SerializeOldAndNewValues_When_Write()
    {
        AuditWriter writer = CreateWriter(null);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.UpdateBasics, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            OldValues: new AllowedAuditValue("old-name"),
            NewValues: new AllowedAuditValue("new-name")));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Contains("old-name", entry.OldValuesJson);
        Assert.Contains("new-name", entry.NewValuesJson);
    }

    [Fact]
    public async Task Should_PersistNullJson_When_WriteWithNullOldAndNewValues()
    {
        AuditWriter writer = CreateWriter(null);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Null(entry.OldValuesJson);
        Assert.Null(entry.NewValuesJson);
    }

    [Fact]
    public async Task Should_BeRedactedFromPersistenceAndTelemetry_When_WriteWithArbitraryValueObjects()
    {
        const string forbidden = "submitted-password-or-secret";
        AuditWriter writer = CreateWriter(null);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client,
            AuditAction.UpdateAuthentication,
            AuditOutcome.Denied,
            AuditReasonCode.ValidationFailed,
            OldValues: new { Password = forbidden },
            NewValues: new { Secret = forbidden }));

        AuditLogRecord entry = Assert.Single(_entries);
        Assert.Equal("{\"redacted\":true}", entry.OldValuesJson);
        Assert.Equal("{\"redacted\":true}", entry.NewValuesJson);
        Assert.DoesNotContain(forbidden,
            string.Join(Environment.NewLine, _logger.Entries.Select(item => item.Message)));
    }

    [Fact]
    public async Task Should_LogTelemetryBeforeAttemptingPersistenceEvenWhenPersistenceFails_When_Write()
    {
        var logger = new RecordingLogger<AuditWriter>();
        var store = new Mock<IAdminAuditStore>();
        bool loggedBeforeWrite = false;
        store.Setup(s => s.WriteAsync(It.IsAny<AuditLogRecord>(), It.IsAny<CancellationToken>()))
            .Callback(() => loggedBeforeWrite = logger.Entries.Any(e => e.Level == LogLevel.Warning))
            .ThrowsAsync(new IOException("Unavailable"));
        using var brokenProvider = new ServiceCollection().AddSingleton(store.Object).BuildServiceProvider();
        var writer = new AuditWriter(
            brokenProvider.GetRequiredService<IServiceScopeFactory>(),
            logger,
            new HttpContextAccessorStub(null),
            TimeProvider.System);

        Exception? exception = await Record.ExceptionAsync(() => writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, AuditOutcome.Denied, AuditReasonCode.NotFound,
            "client-1", Details: "not found")));

        Assert.True(loggedBeforeWrite);
        Assert.Null(exception);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("Client/Create"));
        Assert.Contains(logger.Entries,
            e => e.Level == LogLevel.Error && e.Message.Contains("Failed to persist audit log entry"));
    }

    [Theory]
    [InlineData(AuditOutcome.Succeeded, LogLevel.Information)]
    [InlineData(AuditOutcome.Denied, LogLevel.Warning)]
    [InlineData(AuditOutcome.Failed, LogLevel.Error)]
    public async Task Should_MatchLogLevelToOutcome_When_Write(AuditOutcome outcome, LogLevel expectedLevel)
    {
        var logger = new RecordingLogger<AuditWriter>();
        var writer = new AuditWriter(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            logger,
            new HttpContextAccessorStub(null),
            TimeProvider.System);

        await writer.WriteAsync(new AdminAuditEvent(
            AuditCategory.Client, AuditAction.Create, outcome, AuditReasonCode.Succeeded));

        Assert.Contains(logger.Entries, e => e.Level == expectedLevel);
    }

    private sealed class HttpContextAccessorStub : IHttpContextAccessor
    {
        public HttpContextAccessorStub(HttpContext? context)
        {
            HttpContext = context;
        }

        public HttpContext? HttpContext { get; set; }
    }

    private sealed record AllowedAuditValue(string Name) : IAuditValue;

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();

            public void Dispose()
            {
            }
        }
    }
}