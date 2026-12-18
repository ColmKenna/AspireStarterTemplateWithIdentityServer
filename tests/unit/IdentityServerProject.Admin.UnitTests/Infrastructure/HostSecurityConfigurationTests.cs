using IdentityServerProject.Configuration;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public sealed class HostSecurityConfigurationTests
{
    [Theory]
    [InlineData("auth.example.com")]
    [InlineData("auth.example.com;id.example.com")]
    [InlineData(" auth.example.com ; id.example.com ")]
    public void ValidateAllowedHosts_AcceptsExplicitHostLists(string allowedHosts)
    {
        Exception? exception = Record.Exception(() =>
            HostSecurityConfiguration.ValidateAllowedHosts(allowedHosts));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(";;")]
    [InlineData("*")]
    [InlineData("*.example.com")]
    [InlineData("auth.example.com;*")]
    [InlineData("auth.example.com; *.example.com")]
    public void ValidateAllowedHosts_RejectsBlankOrWildcardValues(string? allowedHosts)
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            HostSecurityConfiguration.ValidateAllowedHosts(allowedHosts));

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://auth.example.com", "https://auth.example.com")]
    [InlineData("  https://auth.example.com:8443/identity  ", "https://auth.example.com:8443/identity")]
    public void ValidateIssuerUri_WhenHttpsRequired_AcceptsCanonicalHttpsUris(string input, string expected)
    {
        string? result = HostSecurityConfiguration.ValidateIssuerUri(input, requireHttps: true);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("http://auth.example.com")]
    [InlineData("not-a-uri")]
    [InlineData("ftp://auth.example.com")]
    [InlineData("https://auth.example.com?foo=bar")]
    [InlineData("https://auth.example.com#section")]
    [InlineData("https://user:pass@auth.example.com")]
    public void ValidateIssuerUri_WhenHttpsRequired_RejectsMissingOrInvalidUris(string? input)
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            HostSecurityConfiguration.ValidateIssuerUri(input, requireHttps: true));

        Assert.Contains("IdentityServer:IssuerUri", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidateIssuerUri_WhenHttpsNotRequired_ReturnsNullWhenUnset(string? input)
    {
        string? result = HostSecurityConfiguration.ValidateIssuerUri(input, requireHttps: false);

        Assert.Null(result);
    }

    [Theory]
    [InlineData("http://localhost:5000", "http://localhost:5000")]
    [InlineData("https://localhost:5001", "https://localhost:5001")]
    public void ValidateIssuerUri_WhenHttpsNotRequired_AcceptsHttpAndHttpsUris(string input, string expected)
    {
        string? result = HostSecurityConfiguration.ValidateIssuerUri(input, requireHttps: false);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("not-a-uri")]
    [InlineData("ftp://localhost:5000")]
    [InlineData("https://localhost:5001?foo=bar")]
    [InlineData("https://localhost:5001#frag")]
    public void ValidateIssuerUri_WhenHttpsNotRequired_RejectsMalformedUris(string input)
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            HostSecurityConfiguration.ValidateIssuerUri(input, requireHttps: false));

        Assert.Contains("IdentityServer:IssuerUri", exception.Message, StringComparison.Ordinal);
    }
}
