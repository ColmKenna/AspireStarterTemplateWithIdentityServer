using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Validation;

public sealed class ScopeValidationHelperTests
{
    [Theory]
    [InlineData("openid")]
    [InlineData("profile")]
    [InlineData("api.read")]
    [InlineData("api:write")]
    [InlineData("api/v1")]
    [InlineData("scope-name")]
    [InlineData("scope_123")]
    [InlineData("urn:example/api-v1.0:read_all")]
    [InlineData("café")]
    public void IsValidScopeName_ValidNames_ReturnsTrue(string name)
    {
        bool result = ScopeValidationHelper.IsValidScopeName(name);

        Assert.True(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("\r\n")]
    public void IsValidScopeName_NullEmptyOrWhitespace_ReturnsFalse(string? name)
    {
        bool result = ScopeValidationHelper.IsValidScopeName(name!);

        Assert.False(result);
    }

    [Theory]
    [InlineData("api read")]
    [InlineData(" openid")]
    [InlineData("openid ")]
    [InlineData("api\tread")]
    [InlineData("api\nread")]
    public void IsValidScopeName_ContainsWhitespace_ReturnsFalse(string name)
    {
        bool result = ScopeValidationHelper.IsValidScopeName(name);

        Assert.False(result);
    }

    [Theory]
    [InlineData("api@read")]
    [InlineData("api!scope")]
    [InlineData("api?query")]
    [InlineData("api*all")]
    [InlineData("api$1")]
    [InlineData("api+plus")]
    [InlineData("api=value")]
    [InlineData("api;semi")]
    [InlineData("api,comma")]
    [InlineData("api(1)")]
    [InlineData("api[1]")]
    [InlineData("api\\read")]
    public void IsValidScopeName_DisallowedCharacters_ReturnsFalse(string name)
    {
        bool result = ScopeValidationHelper.IsValidScopeName(name);

        Assert.False(result);
    }
}
