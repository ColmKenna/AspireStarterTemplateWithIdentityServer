namespace IdentityServerProject.Email;

/// <summary>Delivers one email. Replace this to use an email service that has its own API.</summary>
public interface IEmailTransport
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
