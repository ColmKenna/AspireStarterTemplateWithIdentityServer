using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Users;

namespace IdentityServerProject.Admin.UnitTests.Secrets;

public sealed class SecretSecurityContextTests
{
    [Fact]
    public void Should_InitializeCorrectly_When_CreateWithValidParameters()
    {
        var context = SecretSecurityContext.Create(
            new UserId("user-123"),
            SecretRevealPurpose.ClientCreated,
            "  client-app  ");

        Assert.Equal(new UserId("user-123"), context.ActorSubjectId);
        Assert.Equal(SecretRevealPurpose.ClientCreated, context.Purpose);
        Assert.Equal("client-app", context.TargetId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_ThrowArgumentException_When_CreateWithInvalidTargetId(string? invalidTargetId)
    {
        Assert.Throws<ArgumentException>(() =>
            SecretSecurityContext.Create(
                new UserId("user-123"),
                SecretRevealPurpose.ClientCreated,
                invalidTargetId!));
    }

    [Fact]
    public void Should_MapProperties_When_AddApiResourceSecretCommandToCreateSecretCommand()
    {
        DateTime expiration = new DateTime(2026, 12, 27, 0, 0, 0, DateTimeKind.Utc);
        var apiSecretCmd = new AddApiResourceSecretCommand(ScopeName.Create("api-1"), "Api Secret", expiration);

        var unifiedCmd = apiSecretCmd.ToCreateSecretCommand();

        Assert.Equal("api-1", unifiedCmd.TargetId);
        Assert.Equal("Api Secret", unifiedCmd.Description);
        Assert.Equal(expiration, unifiedCmd.ExpirationUtc);
    }
}