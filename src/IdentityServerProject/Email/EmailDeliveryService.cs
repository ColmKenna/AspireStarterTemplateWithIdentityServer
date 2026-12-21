using System.Threading.Channels;

namespace IdentityServerProject.Email;

/// <summary>
///     Sends queued emails in the background. The account pages answer without waiting, so neither the
///     response time nor a mail server failure shows whether an address has an account. Queued emails are
///     lost if the application stops, and the user can ask for another.
/// </summary>
public sealed class EmailDeliveryService(
    IEmailTransport transport,
    TimeProvider timeProvider,
    ILogger<EmailDeliveryService> logger) : BackgroundService
{
    private const int MaxAttempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly Channel<EmailMessage> _queue = Channel.CreateBounded<EmailMessage>(1_000);

    public void Enqueue(EmailMessage message)
    {
        if (!_queue.Writer.TryWrite(message))
            logger.LogError("The email queue is full. The email '{Subject}' was not sent.", message.Subject);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (EmailMessage message in _queue.Reader.ReadAllAsync(stoppingToken))
            await DeliverAsync(message, stoppingToken);
    }

    private async Task DeliverAsync(EmailMessage message, CancellationToken stoppingToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await transport.SendAsync(message, stoppingToken);
                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                if (attempt == MaxAttempts)
                {
                    logger.LogError(exception, "The email '{Subject}' was not sent after {Attempts} attempts.",
                        message.Subject, MaxAttempts);
                    return;
                }

                logger.LogWarning(exception, "Attempt {Attempt} to send the email '{Subject}' failed.",
                    attempt, message.Subject);
            }

            await Task.Delay(RetryDelay * attempt, timeProvider, stoppingToken);
        }
    }
}
