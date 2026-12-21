using System.Security.Claims;
using System.Text.Json;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.SecretReveals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.SecretReveals;

public sealed class SecretRevealServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly RecordingAuditWriter _auditWriter = new();
    private readonly SqliteConnection _connection;
    private readonly ApplicationDbContext _dbContext;
    private readonly HttpContextAccessor _httpContextAccessor = new();
    private readonly RecordingLogger _logger = new();
    private readonly SecretRevealService _service;
    private readonly FakeTimeProvider _timeProvider = new(Now);

    public SecretRevealServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _dbContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
        SetActor("actor-a");
        _service = new SecretRevealService(
            new EfSecretRevealStore(_dbContext),
            new EphemeralDataProtectionProvider(),
            _httpContextAccessor,
            _timeProvider,
            _auditWriter,
            _logger);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Should_StoreOnlyDigestAndProtectedPayloadAndRevealExactlyOnce_When_IssueAndConsume()
    {
        const string plaintext = "top-secret-value-that-must-not-leak";
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, " client-a "), plaintext);

        SecretRevealRecord stored = await _dbContext.SecretRevealRecords.AsNoTracking().SingleAsync();
        Assert.Equal(32, stored.HandleDigest.Length);
        Assert.Equal("actor-a", stored.ActorSubjectId);
        Assert.Equal("client-a", stored.TargetId);
        Assert.Equal(Now, stored.CreatedUtc);
        Assert.Equal(Now.AddMinutes(5), stored.ExpiresUtc);
        Assert.DoesNotContain(plaintext, stored.ProtectedPayload, StringComparison.Ordinal);
        Assert.DoesNotContain(ticket.Handle, stored.ProtectedPayload, StringComparison.Ordinal);
        Assert.All(new[] { stored.ActorSubjectId, stored.Purpose, stored.TargetId, stored.ProtectedPayload },
            value => Assert.DoesNotContain(ticket.Handle, value, StringComparison.Ordinal));

        SecretRevealConsumeResult first = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), ticket.Handle);
        SecretRevealConsumeResult second = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), ticket.Handle);

        Assert.Equal(SecretRevealConsumeStatus.Revealed, first.Status);
        Assert.Equal(plaintext, first.Plaintext);
        Assert.Equal(SecretRevealConsumeStatus.Unavailable, second.Status);
        Assert.Null(second.Plaintext);
        Assert.Empty(_dbContext.SecretRevealRecords);
        AssertAuditIsRedacted(plaintext, ticket.Handle, stored.ProtectedPayload);
    }

    [Theory]
    [InlineData("actor-b", SecretRevealPurpose.ClientSecretGenerated, "client-a")]
    [InlineData("actor-a", SecretRevealPurpose.ApiResourceSecretGenerated, "client-a")]
    [InlineData("actor-a", SecretRevealPurpose.ClientSecretGenerated, "client-b")]
    public async Task Should_NotConsumeTicket_When_IncorrectBinding(string actor, SecretRevealPurpose purpose, string id)
    {
        var target = new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a");
        var ticket = await _service.IssueAsync(target, "bound-secret");
        SetActor(actor);
        AssertUnavailable(await _service.ConsumeAsync(new SecretRevealTarget(purpose, id), ticket.Handle));
        Assert.Single(_dbContext.SecretRevealRecords);
        SetActor("actor-a");
        var result = await _service.ConsumeAsync(target, ticket.Handle);
        Assert.Equal(SecretRevealConsumeStatus.Revealed, result.Status);
        Assert.Equal("bound-secret", result.Plaintext);
    }

    [Fact]
    public async Task Should_BeRemoved_When_ExpiredTicket()
    {
        var target = new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api");
        var ticket = await _service.IssueAsync(target, "expiring-secret");
        _timeProvider.Advance(TimeSpan.FromMinutes(5));
        AssertUnavailable(await _service.ConsumeAsync(target, ticket.Handle));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not base64url!")]
    [InlineData("AQID")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Should_BeUnavailable_When_InvalidOrMissingHandle(string handle)
    {
        var target = new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api");
        AssertUnavailable(await _service.ConsumeAsync(target, SecretRevealHandle.Create(handle)));
    }

    [Fact]
    public async Task Should_NotConsumeOrIssue_When_AnonymousUser()
    {
        var target = new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api");
        var ticket = await _service.IssueAsync(target, "secret");
        _httpContextAccessor.HttpContext = new DefaultHttpContext();
        AssertUnavailable(await _service.ConsumeAsync(target, ticket.Handle));
        Assert.Single(_dbContext.SecretRevealRecords);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.IssueAsync(target, "secret"));
    }

    [Fact]
    public async Task Should_ReturnUnavailableWithoutRecreatingConsumedRecord_When_UnprotectFailure()
    {
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), "do-not-log-me");
        SecretRevealRecord record = await _dbContext.SecretRevealRecords.SingleAsync();
        record.ProtectedPayload = "invalid-protected-payload";
        await _dbContext.SaveChangesAsync();

        SecretRevealConsumeResult result = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), ticket.Handle);

        AssertUnavailable(result);
        Assert.Empty(_dbContext.SecretRevealRecords);
        Assert.Contains(_auditWriter.Events, audit =>
            audit.Action == AuditAction.Consume
            && audit.Outcome == AuditOutcome.Failed
            && audit.ReasonCode == AuditReasonCode.PersistenceFailure);
        AssertAuditIsRedacted("do-not-log-me", ticket.Handle, "invalid-protected-payload");
        AssertLogsAreRedacted("do-not-log-me", ticket.Handle, "invalid-protected-payload");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_BeRejected_When_IssueInvalidTarget(string targetId)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, targetId), "secret"));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    [Fact]
    public async Task Should_BeRejected_When_IssueWithEmptyPlaintext()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), string.Empty));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    private void SetActor(string subjectId)
    {
        _httpContextAccessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, subjectId) }, "SecretRevealTests"))
        };
    }

    private static void AssertUnavailable(SecretRevealConsumeResult result)
    {
        Assert.Equal(SecretRevealConsumeStatus.Unavailable, result.Status);
        Assert.Null(result.Plaintext);
    }

    private void AssertAuditIsRedacted(params string[] forbiddenValues)
    {
        string auditJson = JsonSerializer.Serialize(_auditWriter.Events);
        foreach (string forbiddenValue in forbiddenValues)
            Assert.DoesNotContain(forbiddenValue, auditJson, StringComparison.Ordinal);
    }

    private void AssertLogsAreRedacted(params string[] forbiddenValues)
    {
        string logText = string.Join(Environment.NewLine, _logger.Messages);
        foreach (string forbiddenValue in forbiddenValues)
            Assert.DoesNotContain(forbiddenValue, logText, StringComparison.Ordinal);
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<AdminAuditEvent> Events { get; } = new();

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger : ILogger<SecretRevealService>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}