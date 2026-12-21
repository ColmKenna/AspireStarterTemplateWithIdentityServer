using IdentityServerProject.Services;

namespace IdentityServerProject.Admin.UnitTests.Validation;

public class LikeExtensionsTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData("plain", "plain")]
    [InlineData("a%_[]b", "a[%][_][[][]]b")]
    public void Should_QuoteSqlServerWildcards_When_EscapeLikePattern(string? input, string? expected) =>
        Assert.Equal(expected, LikeExtensions.EscapeLikePattern(input));
}
