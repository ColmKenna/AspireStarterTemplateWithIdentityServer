using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Sales.Api.UnitTests;

public sealed class AllowedHostsValidationTests
{
    [Theory]
    [InlineData("sales.example.com")]
    [InlineData("sales.example.com;api.example.com")]
    [InlineData(" sales.example.com ; api.example.com ")]
    public void Validate_AcceptsExplicitHostLists(string allowedHosts)
    {
        Exception? exception = Record.Exception(() =>
            AllowedHostsValidation.Validate(allowedHosts));

        Assert.Null(exception);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(";;")]
    [InlineData("*")]
    [InlineData("*.example.com")]
    [InlineData("sales.example.com;*")]
    [InlineData("sales.example.com; *.example.com")]
    public void Validate_RejectsBlankOrWildcardValues(string? allowedHosts)
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            AllowedHostsValidation.Validate(allowedHosts));

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Development", "")]
    [InlineData("Development", "*")]
    [InlineData("Testing", "")]
    [InlineData("Testing", "*")]
    public void ValidateAllowedHosts_SkipsValidationInDevelopmentAndTesting(
        string environmentName,
        string allowedHosts)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environmentName
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AllowedHostsValidation.AllowedHostsKey] = allowedHosts
        });

        Exception? exception = Record.Exception(() => builder.ValidateAllowedHosts());

        Assert.Null(exception);
    }

    [Theory]
    [InlineData("Production", "")]
    [InlineData("Production", "*")]
    [InlineData("Production", "*.example.com")]
    [InlineData("Staging", "")]
    [InlineData("Staging", "*")]
    public void ValidateAllowedHosts_ThrowsOutsideDevelopmentAndTestingForBlankOrWildcard(
        string environmentName,
        string allowedHosts)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environmentName
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AllowedHostsValidation.AllowedHostsKey] = allowedHosts
        });

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            builder.ValidateAllowedHosts());

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", "sales.example.com")]
    [InlineData("Staging", "staging.example.com;api.staging.example.com")]
    public void ValidateAllowedHosts_AcceptsExplicitHostsOutsideDevelopmentAndTesting(
        string environmentName,
        string allowedHosts)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environmentName
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AllowedHostsValidation.AllowedHostsKey] = allowedHosts
        });

        Exception? exception = Record.Exception(() => builder.ValidateAllowedHosts());

        Assert.Null(exception);
    }
}
