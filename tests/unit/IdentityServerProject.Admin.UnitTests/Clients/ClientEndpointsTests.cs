using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class ClientEndpointsTests
{
    [Theory]
    [InlineData("https://example.com/callback", true)]
    [InlineData("http://localhost:5000/signin", true)]
    [InlineData("ftp://example.com", false)]
    [InlineData("not-a-url", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AbsoluteHttpUri_TryCreate_ValidatesCorrectly(string? input, bool expectedSuccess)
    {
        bool success = AbsoluteHttpUri.TryCreate(input, ValidationConstants.MaxClientRedirectUriLength,
            out AbsoluteHttpUri uri, out string? error);
        Assert.Equal(expectedSuccess, success);
        if (expectedSuccess)
        {
            Assert.Null(error);
            Assert.Equal(input!.Trim(), uri.Value);
            Assert.Equal(input.Trim(), (string)uri);
        }
        else
            Assert.NotNull(error);
    }
}