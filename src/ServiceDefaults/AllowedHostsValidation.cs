namespace Microsoft.Extensions.Hosting;

/// <summary>
///     Fail-closed validation for <c>AllowedHosts</c>. Prevents untrusted <c>Host</c> headers from
///     poisoning HTTPS redirect <c>Location</c> headers and host-derived links.
/// </summary>
public static class AllowedHostsValidation
{
    public const string AllowedHostsKey = "AllowedHosts";

    /// <summary>
    ///     Validates that <c>AllowedHosts</c> is configured with at least one explicit host and
    ///     does not contain any wildcard (<c>*</c>) entry.
    /// </summary>
    public static void Validate(string? configuredAllowedHosts)
    {
        if (string.IsNullOrWhiteSpace(configuredAllowedHosts))
            throw new InvalidOperationException(
                $"{AllowedHostsKey} is required outside Development and Testing and must list one or more explicit hostnames.");

        string[] entries = configuredAllowedHosts.Split(
            ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (entries.Length == 0 || entries.Any(entry => entry.Contains('*', StringComparison.Ordinal)))
            throw new InvalidOperationException(
                $"{AllowedHostsKey} must contain explicit hostnames without '*' wildcards outside Development and Testing.");
    }

    /// <summary>
    ///     Enforces fail-closed <c>AllowedHosts</c> validation during host startup outside
    ///     <c>Development</c> and <c>Testing</c> environments.
    /// </summary>
    public static TBuilder ValidateAllowedHosts<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
            Validate(builder.Configuration[AllowedHostsKey]);

        return builder;
    }
}
