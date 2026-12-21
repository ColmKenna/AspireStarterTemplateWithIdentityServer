using Sales.Spa.Bff;

namespace Sales.Api.UnitTests;

public class LocalUrlValidatorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("orders")]
    [InlineData("https://evil.example")]
    [InlineData("http://evil.example/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//example.com")]
    [InlineData("///example.com")]
    [InlineData("/\\example.com")]
    [InlineData("/\t/example.com")]
    [InlineData("/\r/example.com")]
    [InlineData("/\n/example.com")]
    [InlineData("/\0/example.com")]
    [InlineData("/\x7F/example.com")]
    [InlineData("/orders\t")]
    [InlineData("/orders\r\nLocation: https://evil.example")]
    [InlineData("/orders?q=\x1F")]
    public void Should_RejectUnsafeOrControlCharacterUrls_When_IsSafeLocalUrl(string? returnUrl)
    {
        Assert.False(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders")]
    [InlineData("/orders?page=2#top")]
    [InlineData("/orders?q=hello%20world&next=%2Fcheckout")]
    public void Should_AcceptValidLocalUrls_When_IsSafeLocalUrl(string returnUrl)
    {
        Assert.True(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }
}
