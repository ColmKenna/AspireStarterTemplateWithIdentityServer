using System.Net;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Validation;

public class BackChannelLogoutUriValidationTests
{
    [Theory]
    [InlineData("https://client.example.com/backchannel-logout")]
    [InlineData("https://client.example.com:8443/signout-oidc")]
    [InlineData("https://93.184.216.34/logout")]
    [InlineData("https://[2606:2800:220:1:248:1893:25c8:1946]/logout")]
    public void Should_AllowPublicHttpsUris_When_IsValidBackChannelLogoutUriWithStrictPolicy(string uri)
    {
        Assert.True(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/relative/logout")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://client.example.com/logout")]
    [InlineData("http://client.example.com/logout")]
    [InlineData("https://user:pass@client.example.com/logout")]
    [InlineData("https://user@client.example.com/logout")]
    [InlineData("https://@client.example.com/logout")]
    public void Should_RejectUnsafeSchemesAndUserInfo_When_IsValidBackChannelLogoutUriWithStrictPolicy(string? uri)
    {
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData("https://localhost/logout")]
    [InlineData("https://localhost:7203/logout")]
    [InlineData("https://LOCALHOST./logout")]
    [InlineData("https://app.localhost/logout")]
    [InlineData("https://127.0.0.1/logout")]
    [InlineData("https://127.0.0.2:5001/logout")]
    [InlineData("https://127.255.255.254/logout")]
    [InlineData("https://[::1]/logout")]
    [InlineData("https://[::1]:7203/logout")]
    [InlineData("https://[::ffff:127.0.0.1]/logout")]
    [InlineData("https://[::ffff:7f00:1]/logout")]
    public void Should_RejectLoopback_When_IsValidBackChannelLogoutUriWithStrictPolicy(string uri)
    {
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://169.254.0.1/logout")]
    [InlineData("https://[fe80::1]/logout")]
    [InlineData("https://[::ffff:169.254.169.254]/logout")]
    [InlineData("https://0.0.0.0/logout")]
    [InlineData("https://0.1.2.3/logout")]
    [InlineData("https://[::]/logout")]
    [InlineData("https://[::ffff:0.0.0.0]/logout")]
    [InlineData("https://224.0.0.1/logout")]
    [InlineData("https://255.255.255.255/logout")]
    [InlineData("https://[ff02::1]/logout")]
    public void Should_RejectLinkLocalUnspecifiedAndMulticast_When_IsValidBackChannelLogoutUriWithStrictPolicy(string uri)
    {
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData("https://10.0.0.1/logout")]
    [InlineData("https://10.255.255.254/logout")]
    [InlineData("https://172.16.0.1/logout")]
    [InlineData("https://172.31.255.254/logout")]
    [InlineData("https://192.168.0.1/logout")]
    [InlineData("https://192.168.1.100:8443/logout")]
    [InlineData("https://100.64.0.1/logout")]
    [InlineData("https://[fc00::1]/logout")]
    [InlineData("https://[fd12:3456:789a::1]/logout")]
    [InlineData("https://[::ffff:10.0.0.1]/logout")]
    [InlineData("https://[::ffff:172.16.0.1]/logout")]
    [InlineData("https://[::ffff:192.168.1.1]/logout")]
    public void Should_RejectPrivateRanges_When_IsValidBackChannelLogoutUriWithStrictPolicy(string uri)
    {
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData("https://localhost:7203/backchannel-logout")]
    [InlineData("http://localhost:5000/backchannel-logout")]
    [InlineData("https://127.0.0.1:7203/backchannel-logout")]
    [InlineData("https://[::1]:7203/backchannel-logout")]
    [InlineData("http://client.example.com/backchannel-logout")]
    public void Should_AllowLoopbackAndHttp_When_IsValidBackChannelLogoutUriWithDevelopmentPolicy(string uri)
    {
        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);

        Assert.True(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, devPolicy));
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.1/logout")]
    [InlineData("https://192.168.1.1/logout")]
    [InlineData("https://0.0.0.0/logout")]
    [InlineData("https://[::]/logout")]
    [InlineData("https://[fe80::1]/logout")]
    [InlineData("https://user:pass@localhost:7203/logout")]
    public void Should_StillRejectLinkLocalPrivateUnspecifiedAndUserInfo_When_IsValidBackChannelLogoutUriWithDevelopmentPolicy(string uri)
    {
        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);

        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            uri, ValidationConstants.MaxLogoutUriLength, devPolicy));
    }

    [Fact]
    public void Should_AllowConfiguredPrivateHostButStillBlocksMetadata_When_IsValidBackChannelLogoutUriWithExplicitAllowlist()
    {
        var options = new BackChannelLogoutOptions
        {
            AllowedHosts = ["10.20.30.40", "169.254.169.254", "0.0.0.0"]
        };
        BackChannelLogoutPolicy policy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: false, options);

        Assert.True(UriValidationHelper.IsValidBackChannelLogoutUri(
            "https://10.20.30.40/logout", ValidationConstants.MaxLogoutUriLength, policy));

        // Still requires HTTPS outside Development/Testing
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            "http://10.20.30.40/logout", ValidationConstants.MaxLogoutUriLength, policy));

        // Link-local metadata and unspecified addresses remain blocked even if listed
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            "https://169.254.169.254/latest/meta-data/", ValidationConstants.MaxLogoutUriLength, policy));
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(
            "https://0.0.0.0/logout", ValidationConstants.MaxLogoutUriLength, policy));
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("10.0.0.1", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:169.254.169.254", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("64:ff9b::10.0.0.1", false)]
    [InlineData("2002:0a00:0001::1", false)]
    [InlineData("2001:0000:4136:e378:8000:63bf:3fff:fdd2", false)]
    [InlineData("100.63.255.255", true)]
    [InlineData("100.64.0.0", false)]
    [InlineData("100.127.255.255", false)]
    [InlineData("100.128.0.0", true)]
    [InlineData("198.18.0.0", false)]
    [InlineData("198.19.255.255", false)]
    [InlineData("192.0.0.8", false)]
    [InlineData("fec0::1", false)]
    [InlineData("::127.0.0.1", false)]
    [InlineData("::10.0.0.1", false)]
    [InlineData("::93.184.216.34", true)]
    [InlineData("64:ff9b::93.184.216.34", true)]
    [InlineData("2002:5db8:d822::1", true)]
    [InlineData("93.184.216.34", true)]
    [InlineData("172.15.255.255", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:2800:220:1:248:1893:25c8:1946", true)]
    public void Should_ClassifyAddressesAccurately_When_IsAllowedBackChannelLogoutIpAddressWithStrictPolicy(
        string ipString,
        bool expectedAllowed)
    {
        IPAddress address = IPAddress.Parse(ipString);

        Assert.Equal(
            expectedAllowed,
            UriValidationHelper.IsAllowedBackChannelLogoutIpAddress(address, BackChannelLogoutPolicy.Strict));
    }

    [Theory]
    [InlineData("192.0.0.1", false)]
    [InlineData("100.64.0.1", true)]
    [InlineData("198.18.0.1", true)]
    [InlineData("fec0::1", true)]
    [InlineData("fe80::1", false)]
    [InlineData("::", false)]
    [InlineData("ff02::1", false)]
    [InlineData("2001:0::1", false)]
    public void Should_StillRejectProhibitedAddresses_When_AllowlistedHost(string address, bool allowed)
    {
        var policy = BackChannelLogoutPolicy.Create(false, new BackChannelLogoutOptions { AllowedHosts = ["client.test"] });
        Assert.Equal(allowed, UriValidationHelper.IsAllowedBackChannelLogoutIpAddress(IPAddress.Parse(address), policy, "client.test"));
    }

    [Fact]
    public void Should_EnforceLengthAndDefaultToStrictPolicy_When_UriValidation()
    {
        const string url = "https://localhost/logout";
        var policy = BackChannelLogoutPolicy.Create(false, new BackChannelLogoutOptions { AllowedHosts = ["localhost"] });
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(url, url.Length, null));
        Assert.False(UriValidationHelper.IsValidBackChannelLogoutUri(url, url.Length - 1, policy));
        Assert.True(UriValidationHelper.IsValidBackChannelLogoutUri(url, url.Length, policy));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Should_ThrowArgumentOutOfRangeException_When_RequestTimeoutIsNonPositive(int seconds)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BackChannelLogoutPolicy(
                requireHttps: true,
                allowLoopback: false,
                requestTimeout: TimeSpan.FromSeconds(seconds)));

        Assert.Equal("requestTimeout", ex.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Should_ThrowArgumentOutOfRangeException_When_ConnectTimeoutIsNonPositive(int seconds)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BackChannelLogoutPolicy(
                requireHttps: true,
                allowLoopback: false,
                connectTimeout: TimeSpan.FromSeconds(seconds)));

        Assert.Equal("connectTimeout", ex.ParamName);
    }

    [Fact]
    public void Should_ExposeImmutableAllowedHosts_When_PolicyIsConstructed()
    {
        var policy = new BackChannelLogoutPolicy(
            requireHttps: true,
            allowLoopback: false,
            allowedHosts: ["client.test"]);

        Assert.IsNotType<HashSet<string>>(policy.AllowedHosts);

        ICollection<string> collection = Assert.IsAssignableFrom<ICollection<string>>(policy.AllowedHosts);
        Assert.True(collection.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => collection.Add("evil.example.com"));
        Assert.Throws<NotSupportedException>(() => collection.Clear());
        Assert.False(policy.IsHostAllowed("evil.example.com"));
        Assert.True(policy.IsHostAllowed("client.test"));
    }

    [Fact]
    public void Should_MatchHostsCaseInsensitivelyAndDeduplicate_When_AllowedHostsContainsNormalizedDuplicates()
    {
        var policy = new BackChannelLogoutPolicy(
            requireHttps: true,
            allowLoopback: false,
            allowedHosts: ["Client.Test.", "client.test", "  CLIENT.TEST  ", "[::1]", "::1"]);

        Assert.Equal(2, policy.AllowedHosts.Count);
        Assert.True(policy.IsHostAllowed("CLIENT.TEST"));
        Assert.True(policy.IsHostAllowed("client.test."));
        Assert.True(policy.IsHostAllowed("  Client.Test  "));
        Assert.True(policy.IsHostAllowed("::1"));
        Assert.True(policy.IsHostAllowed("[::1]"));
        Assert.False(policy.IsHostAllowed("other.test"));
    }

    [Fact]
    public void Should_ProduceEmptyAllowlist_When_AllowedHostsIsNullOrEmptyOrBlank()
    {
        var nullPolicy = new BackChannelLogoutPolicy(requireHttps: true, allowLoopback: false, allowedHosts: null);
        var emptyPolicy = new BackChannelLogoutPolicy(requireHttps: true, allowLoopback: false, allowedHosts: []);
        var blankPolicy = new BackChannelLogoutPolicy(requireHttps: true, allowLoopback: false, allowedHosts: ["", "   ", "."]);

        foreach (BackChannelLogoutPolicy policy in new[] { nullPolicy, emptyPolicy, blankPolicy })
        {
            Assert.Empty(policy.AllowedHosts);
            Assert.IsNotType<HashSet<string>>(policy.AllowedHosts);
            Assert.False(policy.IsHostAllowed("client.test"));
            Assert.False(policy.IsHostAllowed(null));
            Assert.False(policy.IsHostAllowed(""));
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    [InlineData(1, true)]
    [InlineData(8, true)]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public void Should_ValidateMaxConcurrencyBounds_When_EvaluatingOptions(int maxConcurrency, bool expectedValid)
    {
        var options = new BackChannelLogoutOptions { MaxConcurrency = maxConcurrency };

        Assert.Equal(expectedValid, options.IsMaxConcurrencyValid);
        Assert.Equal(expectedValid, options.IsValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(33)]
    public void Should_ThrowArgumentOutOfRangeException_When_MaxConcurrencyIsOutOfRange(int maxConcurrency)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BackChannelLogoutPolicy(
                requireHttps: true,
                allowLoopback: false,
                maxConcurrency: maxConcurrency));

        Assert.Equal("maxConcurrency", ex.ParamName);
    }

    [Fact]
    public void Should_ApplyConfiguredMaxConcurrencyAndFallbackWhenInvalid_When_CreatePolicy()
    {
        BackChannelLogoutPolicy defaultPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: false);
        Assert.Equal(BackChannelLogoutOptions.DefaultMaxConcurrency, defaultPolicy.MaxConcurrency);

        BackChannelLogoutPolicy customPolicy = BackChannelLogoutPolicy.Create(
            isDevelopmentOrTesting: false,
            new BackChannelLogoutOptions { MaxConcurrency = 16 });
        Assert.Equal(16, customPolicy.MaxConcurrency);

        BackChannelLogoutPolicy fallbackPolicy = BackChannelLogoutPolicy.Create(
            isDevelopmentOrTesting: false,
            new BackChannelLogoutOptions { MaxConcurrency = 0 });
        Assert.Equal(BackChannelLogoutOptions.DefaultMaxConcurrency, fallbackPolicy.MaxConcurrency);
    }
}
