namespace IdentityServerProject.Services.Validation;

/// <summary>
///     Configuration options for back-channel logout URI validation and outbound HTTP egress filtering.
/// </summary>
public sealed class BackChannelLogoutOptions
{
    public const string SectionName = "IdentityServer:BackChannelLogout";
    public const int DefaultTimeoutSeconds = 10;
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 60;

    /// <summary>
    ///     Optional explicit list of hostnames or IP literals allowed for back-channel logout
    ///     (for example, local development or explicitly trusted private-network clients).
    ///     Link-local, multicast, and unspecified addresses remain blocked even when allowlisted.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>
    ///     Total request timeout in seconds for outbound back-channel logout HTTP requests.
    /// </summary>
    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

    public bool IsValid => TimeoutSeconds is >= MinTimeoutSeconds and <= MaxTimeoutSeconds;
}

/// <summary>
///     Effective policy governing back-channel logout URI validation and outbound HTTP egress filtering.
/// </summary>
public sealed class BackChannelLogoutPolicy
{
    public static readonly TimeSpan DefaultRequestTimeout =
        TimeSpan.FromSeconds(BackChannelLogoutOptions.DefaultTimeoutSeconds);

    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Fail-closed production policy: requires HTTPS and rejects loopback, link-local,
    ///     unspecified, multicast, and private network destinations.
    /// </summary>
    public static BackChannelLogoutPolicy Strict { get; } = new(
        requireHttps: true,
        allowLoopback: false,
        allowedHosts: null,
        requestTimeout: DefaultRequestTimeout,
        connectTimeout: DefaultConnectTimeout);

    private readonly HashSet<string> _allowedHosts;

    public BackChannelLogoutPolicy(
        bool requireHttps,
        bool allowLoopback,
        IEnumerable<string>? allowedHosts = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? connectTimeout = null)
    {
        RequireHttps = requireHttps;
        AllowLoopback = allowLoopback;

        TimeSpan resolvedRequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        if (resolvedRequestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout), "Request timeout must be positive.");

        TimeSpan resolvedConnectTimeout = connectTimeout ?? DefaultConnectTimeout;
        if (resolvedConnectTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(connectTimeout), "Connect timeout must be positive.");

        RequestTimeout = resolvedRequestTimeout;
        ConnectTimeout = resolvedConnectTimeout <= resolvedRequestTimeout
            ? resolvedConnectTimeout
            : resolvedRequestTimeout;

        _allowedHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (allowedHosts is not null)
        {
            foreach (string host in allowedHosts)
            {
                string normalized = NormalizeHost(host);
                if (normalized.Length > 0)
                    _allowedHosts.Add(normalized);
            }
        }
    }

    public bool RequireHttps { get; }
    public bool AllowLoopback { get; }
    public IReadOnlySet<string> AllowedHosts => _allowedHosts;
    public TimeSpan RequestTimeout { get; }
    public TimeSpan ConnectTimeout { get; }

    public static BackChannelLogoutPolicy Create(bool isDevelopmentOrTesting, BackChannelLogoutOptions? options = null)
    {
        TimeSpan requestTimeout = options is not null && options.IsValid
            ? TimeSpan.FromSeconds(options.TimeoutSeconds)
            : DefaultRequestTimeout;

        return new BackChannelLogoutPolicy(
            requireHttps: !isDevelopmentOrTesting,
            allowLoopback: isDevelopmentOrTesting,
            allowedHosts: options?.AllowedHosts,
            requestTimeout: requestTimeout,
            connectTimeout: DefaultConnectTimeout);
    }

    public bool IsHostAllowed(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || _allowedHosts.Count == 0)
            return false;

        return _allowedHosts.Contains(NormalizeHost(host));
    }

    internal static string NormalizeHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return string.Empty;

        string trimmed = host.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '[' && trimmed[^1] == ']')
            trimmed = trimmed[1..^1];

        return trimmed.TrimEnd('.');
    }
}
