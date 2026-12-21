using Sales.Api.Features;

namespace Sales.Api.UnitTests;

public sealed class CursorPaginationQueryValidatorTests
{
    [Fact]
    public void Should_UseDefaultLimitAndReturnNullErrors_When_LimitAndCursorAreNull()
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit: null,
            cursor: null,
            defaultLimit: 50,
            maxLimit: 200,
            isValidCursor: static _ => false,
            out int effectiveLimit);

        Assert.Null(errors);
        Assert.Equal(50, effectiveLimit);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("50", 50)]
    [InlineData("200", 200)]
    public void Should_ParseLimitAndAcceptValidCursor_When_InputsAreValid(string limit, int expectedLimit)
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor: "valid-cursor",
            defaultLimit: 50,
            maxLimit: 200,
            isValidCursor: static value => value == "valid-cursor",
            out int effectiveLimit);

        Assert.Null(errors);
        Assert.Equal(expectedLimit, effectiveLimit);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("201")]
    public void Should_ReturnLimitError_When_LimitIsOutOfRange(string limit)
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor: null,
            defaultLimit: 50,
            maxLimit: 200,
            isValidCursor: static _ => true,
            out _);

        Assert.NotNull(errors);
        string[] limitErrors = Assert.Contains("limit", errors);
        Assert.Equal(["Limit must be an integer between 1 and 200."], limitErrors);
        Assert.DoesNotContain("cursor", errors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("12.5")]
    public void Should_ReturnLimitError_When_LimitIsNotAnInteger(string limit)
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor: null,
            defaultLimit: 50,
            maxLimit: 200,
            isValidCursor: static _ => true,
            out _);

        Assert.NotNull(errors);
        string[] limitErrors = Assert.Contains("limit", errors);
        Assert.Equal(["Limit must be an integer between 1 and 200."], limitErrors);
        Assert.DoesNotContain("cursor", errors);
    }

    [Fact]
    public void Should_ReturnCursorError_When_CursorIsInvalid()
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit: "25",
            cursor: "bad-cursor",
            defaultLimit: 50,
            maxLimit: 200,
            isValidCursor: static _ => false,
            out int effectiveLimit);

        Assert.NotNull(errors);
        Assert.Equal(25, effectiveLimit);
        Assert.DoesNotContain("limit", errors);
        string[] cursorErrors = Assert.Contains("cursor", errors);
        Assert.Equal(["Cursor is invalid."], cursorErrors);
    }

    [Fact]
    public void Should_ReturnBothLimitAndCursorErrors_When_BothInputsAreInvalid()
    {
        Dictionary<string, string[]>? errors = CursorPaginationQueryValidator.Validate(
            limit: "not-a-number",
            cursor: "bad-cursor",
            defaultLimit: 50,
            maxLimit: 100,
            isValidCursor: static _ => false,
            out _);

        Assert.NotNull(errors);
        Assert.Equal(2, errors.Count);
        Assert.Equal(["Limit must be an integer between 1 and 100."], Assert.Contains("limit", errors));
        Assert.Equal(["Cursor is invalid."], Assert.Contains("cursor", errors));
    }
}
