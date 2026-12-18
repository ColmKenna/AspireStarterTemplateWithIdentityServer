namespace IdentityServerProject.Security;

/// <summary>
///     Thrown when an outbound back-channel logout HTTP request targets a disallowed
///     scheme, host, or DNS-resolved IP address.
/// </summary>
public sealed class BackChannelLogoutEgressBlockedException : InvalidOperationException
{
    public BackChannelLogoutEgressBlockedException(string message)
        : base(message)
    {
    }
}
