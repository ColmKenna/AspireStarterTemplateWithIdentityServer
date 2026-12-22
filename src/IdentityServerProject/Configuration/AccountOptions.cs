using System.ComponentModel.DataAnnotations;

namespace IdentityServerProject.Configuration;

/// <summary>Settings for the account pages, read from the <c>Accounts</c> section.</summary>
public sealed class AccountOptions
{
    public const string SectionName = "Accounts";

    /// <summary>
    ///     Lets visitors create their own account. Off by default. It needs email, because a new
    ///     account cannot sign in until its address is confirmed.
    /// </summary>
    public bool AllowRegistration { get; set; }

    /// <summary>The name shown on every page, in emails and in authenticator apps.</summary>
    [Required]
    public string ApplicationName { get; set; } = "IdentityServer";
}
