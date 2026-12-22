using IdentityServerProject.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Email;

/// <summary>Writes the account emails and queues them for delivery.</summary>
public sealed class AccountEmailSender(
    EmailDeliveryService delivery,
    IMemoryCache cache,
    IOptions<AccountOptions> options)
{
    /// <summary>The shortest time between two emails of one kind to one address.</summary>
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    private readonly string _application = options.Value.ApplicationName;

    public void SendConfirmation(string email, string link) => Send(
        email,
        $"Confirm your email address for {_application}",
        $"""
         Someone used this address to create a {_application} account. If it was you, confirm the address here:

         {link}

         If it was not you, ignore this email. The account cannot be used until the address is confirmed.
         """);

    public void SendAlreadyRegistered(string email, string signInLink, string forgotPasswordLink) => Send(
        email,
        $"You already have a {_application} account",
        $"""
         Someone tried to create a {_application} account with this address, but one already exists.

         Sign in: {signInLink}
         If you forgot your password, or never confirmed your address: {forgotPasswordLink}

         If it was not you, ignore this email. Nothing has changed.
         """);

    public void SendPasswordReset(string email, string link) => Send(
        email,
        $"Reset your {_application} password",
        $"""
         Someone asked to reset the password for your {_application} account. Choose a new password here:

         {link}

         If it was not you, ignore this email. Your password has not changed.
         """);

    private void Send(string email, string subject, string body)
    {
        // Stops the public forms from being used to flood someone's inbox.
        var key = (nameof(AccountEmailSender), subject, email.ToUpperInvariant());
        if (cache.TryGetValue(key, out _))
            return;

        cache.Set(key, true, Cooldown);
        delivery.Enqueue(new EmailMessage(email, subject, body));
    }
}
