using IdentityServerProject.Pages.Shared;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Identity;

namespace IdentityServerProject.Admin.UnitTests.Shared;

public class PolicyHintFormattersTests
{
    [Fact]
    public void PasswordPolicyHint_Format_FormatsDefaultProgramPolicy()
    {
        var options = new PasswordOptions { RequiredLength = 8 };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal(
            "At least 8 characters, including an uppercase letter, a lowercase letter, a number, and a symbol.",
            result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_TreatsNullOptionsAsIdentityDefaults()
    {
        string result = PasswordPolicyHint.Format(null);

        Assert.Equal(
            "At least 6 characters, including an uppercase letter, a lowercase letter, a number, and a symbol.",
            result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_IncludesUniqueCharactersWhenGreaterThanOne()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 12,
            RequireUppercase = true,
            RequireLowercase = true,
            RequireDigit = true,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 4
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal(
            "At least 12 characters, including an uppercase letter, a lowercase letter, and a number, with at least 4 unique characters.",
            result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesTwoCharacterClassesWithoutOxfordComma()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 10,
            RequireUppercase = true,
            RequireLowercase = false,
            RequireDigit = true,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 1
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("At least 10 characters, including an uppercase letter and a number.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesSingleCharacterClass()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 1,
            RequireUppercase = false,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = true,
            RequiredUniqueChars = 1
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("At least 1 character, including a symbol.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesLengthOnlyPolicy()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 14,
            RequireUppercase = false,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 1
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("At least 14 characters.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesLengthAndUniqueCharsOnly()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 10,
            RequireUppercase = false,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 5
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("At least 10 characters, with at least 5 unique characters.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesZeroLengthWithCharacterClasses()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 0,
            RequireUppercase = true,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 3
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("Must include an uppercase letter, with at least 3 unique characters.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesZeroLengthWithOnlyUniqueChars()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 0,
            RequireUppercase = false,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 3
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("Must include at least 3 unique characters.", result);
    }

    [Fact]
    public void PasswordPolicyHint_Format_HandlesUnrestrictedPolicy()
    {
        var options = new PasswordOptions
        {
            RequiredLength = 0,
            RequireUppercase = false,
            RequireLowercase = false,
            RequireDigit = false,
            RequireNonAlphanumeric = false,
            RequiredUniqueChars = 1
        };

        string result = PasswordPolicyHint.Format(options);

        Assert.Equal("No specific complexity requirements.", result);
    }

    [Fact]
    public void LifetimeRangeHint_Format_MatchesAllValidationConstantsRanges()
    {
        Assert.Equal(
            "Between 60 and 86400 seconds (1 minute to 24 hours).",
            LifetimeRangeHint.Format(
                ValidationConstants.MinAccessTokenLifetime,
                ValidationConstants.MaxAccessTokenLifetime));

        Assert.Equal(
            "Between 60 and 3600 seconds (1 minute to 1 hour).",
            LifetimeRangeHint.Format(
                ValidationConstants.MinIdentityTokenLifetime,
                ValidationConstants.MaxIdentityTokenLifetime));

        Assert.Equal(
            "Between 60 and 31536000 seconds (1 minute to 365 days).",
            LifetimeRangeHint.Format(
                ValidationConstants.MinRefreshTokenLifetime,
                ValidationConstants.MaxAbsoluteRefreshTokenLifetime));

        Assert.Equal(
            "Between 60 and 15552000 seconds (1 minute to 180 days). Cannot exceed the absolute refresh token lifetime.",
            LifetimeRangeHint.Format(
                ValidationConstants.MinRefreshTokenLifetime,
                ValidationConstants.MaxSlidingRefreshTokenLifetime,
                "Cannot exceed the absolute refresh token lifetime."));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(45, "45 seconds")]
    [InlineData(60, "1 minute")]
    [InlineData(300, "5 minutes")]
    [InlineData(3600, "1 hour")]
    [InlineData(7200, "2 hours")]
    [InlineData(86400, "24 hours")]
    [InlineData(172800, "2 days")]
    [InlineData(15552000, "180 days")]
    [InlineData(31536000, "365 days")]
    public void LifetimeRangeHint_FormatDuration_UsesExpectedUnitAndPluralization(int seconds, string expected)
    {
        Assert.Equal(expected, LifetimeRangeHint.FormatDuration(seconds));
    }

    [Fact]
    public void LifetimeRangeHint_Format_OmitsRedundantParentheticalWhenBoundsAreSubMinute()
    {
        Assert.Equal("Between 10 and 45 seconds.", LifetimeRangeHint.Format(10, 45));
    }
}
