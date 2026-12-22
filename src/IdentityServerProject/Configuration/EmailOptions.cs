using System.ComponentModel.DataAnnotations;
using MailKit.Security;

namespace IdentityServerProject.Configuration;

/// <summary>
///     The SMTP server for account emails, read from the <c>Email</c> section. Email is off, and the
///     pages that need it are unavailable, while <see cref="Host" /> is empty.
/// </summary>
public sealed class EmailOptions : IValidatableObject
{
    public const string SectionName = "Email";

    public string? Host { get; set; }

    [Range(1, 65535)] public int Port { get; set; } = 587;

    public EmailSecurity Security { get; set; } = EmailSecurity.StartTls;

    public string? Username { get; set; }
    public string? Password { get; set; }

    [EmailAddress] public string? FromAddress { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!IsConfigured)
            yield break;

        if (string.IsNullOrWhiteSpace(FromAddress))
            yield return new ValidationResult("Email:FromAddress is required when Email:Host is set.");

        if (!string.IsNullOrEmpty(Username) && string.IsNullOrEmpty(Password))
            yield return new ValidationResult("Email:Password is required when Email:Username is set.");

        if (!string.IsNullOrEmpty(Username) && Security == EmailSecurity.None)
            yield return new ValidationResult(
                "Email:Security must be StartTls or Tls when Email:Username is set, so the password is encrypted.");
    }
}

public enum EmailSecurity
{
    /// <summary>Connects in plain text and requires an upgrade to TLS. Usual on port 587.</summary>
    StartTls = SecureSocketOptions.StartTls,

    /// <summary>Uses TLS from the start. Usual on port 465.</summary>
    Tls = SecureSocketOptions.SslOnConnect,

    /// <summary>No encryption. Only for a local test server or a trusted relay.</summary>
    None = SecureSocketOptions.None
}
