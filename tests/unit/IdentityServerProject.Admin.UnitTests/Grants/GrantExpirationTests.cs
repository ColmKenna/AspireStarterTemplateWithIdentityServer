using IdentityServerProject.Services.Grants;

namespace IdentityServerProject.Admin.UnitTests.Grants;

public class GrantExpirationTests
{
    [Theory]
    [InlineData(null, "Never")]
    [InlineData(-5, "Expired")]
    [InlineData(120, "in 2 hours")]
    [InlineData(2880, "in 2 days")]
    public void Should_CalculateCorrectRelativeTimes_When_FormatRelativeExpiration(int? minutesFromNow, string expectedFormat)
    {
        var now = new DateTime(2026, 7, 21, 12, 0, 0, DateTimeKind.Utc);
        DateTime? expiration = minutesFromNow.HasValue ? now.AddMinutes(minutesFromNow.Value) : null;

        string formatted = GrantListService.FormatRelativeExpiration(expiration, now);

        Assert.Equal(expectedFormat, formatted);
    }
}
