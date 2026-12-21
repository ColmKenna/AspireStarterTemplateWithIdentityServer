using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Validation;

public class CorsOriginTests
{
    [Theory]
    [InlineData("https://example.com/path")]
    [InlineData("https://example.com?query=value")]
    [InlineData("https://example.com#fragment")]
    [InlineData("https://user@example.com")]
    [InlineData("ftp://example.com")]
    public void Should_BeRejected_When_TryNormalizeCorsOriginWithNonOriginValues(string value)
    {
        Assert.False(UriValidationHelper.TryNormalizeCorsOrigin(
            value, ValidationConstants.MaxClientCorsOriginLength, out _));
    }

    [Fact]
    public void Should_BeRemoved_When_TryNormalizeCorsOriginWithRootTrailingSlash()
    {
        Assert.True(UriValidationHelper.TryNormalizeCorsOrigin(
            "https://Example.com:8443/", ValidationConstants.MaxClientCorsOriginLength, out string normalized));
        Assert.Equal("https://example.com:8443", normalized);
    }
}
