using System.Collections.Frozen;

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
    public const int DefaultMaxConcurrency = 8;
    public const int MinMaxConcurrency = 1;
    public const int MaxMaxConcurrency = 32;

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

    /// <summary>
    ///     Maximum number of concurrent back-channel logout notifications dispatched in parallel.
    /// </summary>
    public int MaxConcurrency { get; set; } = DefaultMaxConcurrency;

    public bool IsTimeoutValid => TimeoutSeconds is >= MinTimeoutSeconds and <= MaxTimeoutSeconds;

    public bool IsMaxConcurrencyValid => MaxConcurrency is >= MinMaxConcurrency and <= MaxMaxConcurrency;

    public bool IsValid => IsTimeoutValid && IsMaxConcurrencyValid;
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
        connectTimeout: DefaultConnectTimeout,
        maxConcurrency: BackChannelLogoutOptions.DefaultMaxConcurrency);

    private readonly FrozenSet<string> _allowedHosts;

    public BackChannelLogoutPolicy(
        bool requireHttps,
        bool allowLoopback,
        IEnumerable<string>? allowedHosts = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? connectTimeout = null,
        int maxConcurrency = BackChannelLogoutOptions.DefaultMaxConcurrency)
    {
        RequireHttps = requireHttps;
        AllowLoopback = allowLoopback;

        TimeSpan resolvedRequestTimeout = requestTimeout ?? DefaultRequestTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            resolvedRequestTimeout,
            TimeSpan.Zero,
            nameof(requestTimeout));

        TimeSpan resolvedConnectTimeout = connectTimeout ?? DefaultConnectTimeout;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            resolvedConnectTimeout,
            TimeSpan.Zero,
            nameof(connectTimeout));

        ArgumentOutOfRangeException.ThrowIfLessThan(
            maxConcurrency,
            BackChannelLogoutOptions.MinMaxConcurrency,
            nameof(maxConcurrency));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            maxConcurrency,
            BackChannelLogoutOptions.MaxMaxConcurrency,
            nameof(maxConcurrency));

        RequestTimeout = resolvedRequestTimeout;
        ConnectTimeout = resolvedConnectTimeout <= resolvedRequestTimeout
            ? resolvedConnectTimeout
            : resolvedRequestTimeout;
        MaxConcurrency = maxConcurrency;

        _allowedHosts = allowedHosts is null
            ? FrozenSet<string>.Empty
            : allowedHosts
                .Select(NormalizeHost)
                .Where(normalized => normalized.Length > 0)
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    public bool RequireHttps { get; }
    public bool AllowLoopback { get; }
    public IReadOnlySet<string> AllowedHosts => _allowedHosts;
    public TimeSpan RequestTimeout { get; }
    public TimeSpan ConnectTimeout { get; }
    public int MaxConcurrency { get; }

    public static BackChannelLogoutPolicy Create(bool isDevelopmentOrTesting, BackChannelLogoutOptions? options = null)
    {
        TimeSpan requestTimeout = options is not null && options.IsTimeoutValid
            ? TimeSpan.FromSeconds(options.TimeoutSeconds)
            : DefaultRequestTimeout;

        int maxConcurrency = options is not null && options.IsMaxConcurrencyValid
            ? options.MaxConcurrency
            : BackChannelLogoutOptions.DefaultMaxConcurrency;

        return new BackChannelLogoutPolicy(
            requireHttps: !isDevelopmentOrTesting,
            allowLoopback: isDevelopmentOrTesting,
            allowedHosts: options?.AllowedHosts,
            requestTimeout: requestTimeout,
            connectTimeout: DefaultConnectTimeout,
            maxConcurrency: maxConcurrency);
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
