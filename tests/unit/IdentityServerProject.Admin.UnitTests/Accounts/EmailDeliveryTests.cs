using System.Collections.Concurrent;
using IdentityServerProject.Configuration;
using IdentityServerProject.Email;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.UnitTests.Accounts;

public sealed class EmailDeliveryTests
{
    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(2, 3, true)]
    [InlineData(5, 3, false)]
    public async Task Should_RetryThenContinueWithNextEmail_When_ServerFails(
        int failures, int expectedAttempts, bool isDelivered)
    {
        var transport = new StubTransport { FailuresBeforeSuccess = failures };
        using var delivery = CreateDelivery(transport);
        await delivery.StartAsync(CancellationToken.None);

        delivery.Enqueue(new EmailMessage("first@example.com", "First", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts);
        transport.FailuresBeforeSuccess = 0;
        delivery.Enqueue(new EmailMessage("second@example.com", "Second", ""));
        await transport.WaitForAttemptsAsync(expectedAttempts + 1);

        Assert.Equal(isDelivered ? ["First", "Second"] : ["Second"], transport.Delivered.Select(m => m.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Should_SendOncePerKindAndAddress_When_RequestedRepeatedly()
    {
        var transport = new StubTransport();
        using var delivery = CreateDelivery(transport);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var emails = new AccountEmailSender(delivery, cache, Options.Create(new AccountOptions { ApplicationName = "Contoso" }));
        await delivery.StartAsync(CancellationToken.None);

        emails.SendPasswordReset("a@example.com", "https://one");
        emails.SendPasswordReset("A@EXAMPLE.COM", "https://two");
        emails.SendConfirmation("a@example.com", "https://three");
        emails.SendPasswordReset("b@example.com", "https://four");
        await transport.WaitForAttemptsAsync(3);

        Assert.Equal(["a@example.com", "a@example.com", "b@example.com"], transport.Delivered.Select(m => m.To));
        Assert.Contains("https://one", transport.Delivered.First().Body);
        Assert.All(transport.Delivered, message => Assert.Contains("Contoso", message.Subject));
        await delivery.StopAsync(CancellationToken.None);
    }

    private static EmailDeliveryService CreateDelivery(IEmailTransport transport) =>
        new(transport, new InstantTimeProvider(), NullLogger<EmailDeliveryService>.Instance);

    private sealed class StubTransport : IEmailTransport
    {
        private readonly SemaphoreSlim _attempted = new(0);
        private int _attempts;

        public int FailuresBeforeSuccess { get; set; }
        public ConcurrentQueue<EmailMessage> Delivered { get; } = new();

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            bool isFailure = _attempts++ < FailuresBeforeSuccess;
            if (!isFailure)
                Delivered.Enqueue(message);
            _attempted.Release();
            return isFailure ? throw new IOException("The server is unavailable.") : Task.CompletedTask;
        }

        public async Task WaitForAttemptsAsync(int total)
        {
            while (_attempts < total)
                Assert.True(await _attempted.WaitAsync(TimeSpan.FromSeconds(10)), "No further attempt was made.");
        }
    }

    /// <summary>Runs retry delays at once.</summary>
    private sealed class InstantTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
