using IdentityServerProject.Configuration;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace IdentityServerProject.Email;

public sealed class SmtpEmailTransport(
    IOptions<EmailOptions> emailOptions,
    IOptions<AccountOptions> accountOptions) : IEmailTransport
{
    // Startup validation makes sure the values used below are set.
    private readonly EmailOptions _options = emailOptions.Value;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(accountOptions.Value.ApplicationName, _options.FromAddress!));
        mail.To.Add(new MailboxAddress(null, message.To));
        mail.Subject = message.Subject;
        mail.Body = new TextPart("plain") { Text = message.Body };

        using var client = new SmtpClient { Timeout = 15_000 };
        await client.ConnectAsync(_options.Host!, _options.Port, (SecureSocketOptions)_options.Security, cancellationToken);
        if (!string.IsNullOrEmpty(_options.Username))
            await client.AuthenticateAsync(_options.Username, _options.Password!, cancellationToken);
        await client.SendAsync(new SmtpSendRequest(mail), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }
}
