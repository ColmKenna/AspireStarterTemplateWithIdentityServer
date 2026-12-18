using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class ClientAuthenticationValidatorTests
{
    [Fact]
    public void ValidateAndNormalize_ValidInputs_NormalizesTrimsAndDeduplicates()
    {
        var errors = new ValidationErrorDictionary();

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: [" authorization_code ", "authorization_code", "  ", "client_credentials"],
            redirectUris: [" https://example.com/cb ", "https://example.com/cb", ""],
            postLogoutRedirectUris: [" https://example.com/out ", "https://example.com/out", "   "],
            corsOrigins: [" https://EXAMPLE.com:443/ ", "https://example.com", "http://localhost:5173/"],
            errors: errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            frontChannelLogoutUri: " https://example.com/front ",
            backChannelLogoutUri: "   ");

        Assert.False(errors.HasErrors);
        Assert.Equal(["authorization_code", "client_credentials"], result.GrantTypes);
        Assert.Equal(["https://example.com/cb"], result.RedirectUris);
        Assert.Equal(["https://example.com/out"], result.PostLogoutRedirectUris);
        Assert.Equal(["https://example.com", "http://localhost:5173"], result.CorsOrigins);
        Assert.Equal("https://example.com/front", result.FrontChannelLogoutUri);
        Assert.Null(result.BackChannelLogoutUri);
    }

    [Fact]
    public void ValidateAndNormalize_EmptyGrantTypes_WhenOptional_ProducesNoErrors()
    {
        var errors = new ValidationErrorDictionary();

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: ["  ", ""],
            redirectUris: null,
            postLogoutRedirectUris: null,
            corsOrigins: null,
            errors: errors,
            fieldPrefix: string.Empty,
            requireGrantType: false,
            validateLogoutUris: false);

        Assert.False(errors.HasErrors);
        Assert.Empty(result.GrantTypes);
        Assert.Empty(result.RedirectUris);
        Assert.Empty(result.PostLogoutRedirectUris);
        Assert.Empty(result.CorsOrigins);
    }

    [Fact]
    public void ValidateAndNormalize_EmptyGrantTypes_WhenRequired_AddsPrefixedError()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: ["   "],
            redirectUris: [],
            postLogoutRedirectUris: [],
            corsOrigins: [],
            errors: errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true);

        Assert.True(errors.HasErrors);
        Assert.Single(errors.Keys);
        Assert.True(errors.TryGetValue("Input.GrantTypes", out string[]? messages));
        Assert.Equal(["At least one grant type must be selected."], messages);
    }

    [Fact]
    public void ValidateAndNormalize_UnprefixedInvalidFields_PopulatesCanonicalUnprefixedKeys()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: [new string('g', ValidationConstants.MaxGrantTypeLength + 1)],
            redirectUris: ["ftp://example.com/callback"],
            postLogoutRedirectUris: ["/relative/logout"],
            corsOrigins: ["https://example.com/with-path"],
            errors: errors,
            fieldPrefix: string.Empty,
            requireGrantType: false,
            validateLogoutUris: false,
            frontChannelLogoutUri: "not-a-uri",
            backChannelLogoutUri: "not-a-uri");

        Assert.Equal(4, errors.Count);
        Assert.Contains("GrantTypes", errors.Keys);
        Assert.Contains("RedirectUris", errors.Keys);
        Assert.Contains("PostLogoutRedirectUris", errors.Keys);
        Assert.Contains("CorsOrigins", errors.Keys);
        Assert.DoesNotContain("FrontChannelLogoutUri", errors.Keys);
        Assert.DoesNotContain("BackChannelLogoutUri", errors.Keys);
    }

    [Fact]
    public void ValidateAndNormalize_PrefixedInvalidFieldsIncludingLogoutUris_PopulatesAllCanonicalKeys()
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: [new string('g', ValidationConstants.MaxGrantTypeLength + 1)],
            redirectUris: ["https://example.com/" + new string('r', ValidationConstants.MaxClientRedirectUriLength)],
            postLogoutRedirectUris:
            ["https://example.com/" + new string('p', ValidationConstants.MaxClientPostLogoutRedirectUriLength)],
            corsOrigins: ["https://example.com/" + new string('c', ValidationConstants.MaxClientCorsOriginLength)],
            errors: errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            frontChannelLogoutUri: "https://example.com/" + new string('f', ValidationConstants.MaxLogoutUriLength),
            backChannelLogoutUri: "javascript:alert(1)");

        Assert.Equal(6, errors.Count);
        Assert.Equal(
            [$"Grant types cannot exceed {ValidationConstants.MaxGrantTypeLength} characters."],
            errors["Input.GrantTypes"]);
        Assert.Equal(
            ["Each Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["Input.RedirectUris"]);
        Assert.Equal(
            ["Each Post-Logout Redirect URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["Input.PostLogoutRedirectUris"]);
        Assert.Equal(
            ["Each CORS Origin must contain only an HTTP or HTTPS scheme, host, and optional port."],
            errors["Input.CorsOrigins"]);
        Assert.Equal(
            ["Front-channel logout URI must be an absolute HTTP or HTTPS URL within the configured length limit."],
            errors["Input.FrontChannelLogoutUri"]);
        Assert.Equal(
            ["Back-channel logout URI must be an absolute HTTPS URL targeting an allowed public host within the configured length limit."],
            errors["Input.BackChannelLogoutUri"]);
    }

    [Theory]
    [InlineData("http://client.example.com/logout")]
    [InlineData("https://127.0.0.1/logout")]
    [InlineData("https://localhost:7203/logout")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://10.0.0.1/logout")]
    [InlineData("https://[::ffff:127.0.0.1]/logout")]
    [InlineData("https://user:pass@client.example.com/logout")]
    public void ValidateAndNormalize_StrictPolicy_RejectsUnsafeBackChannelLogoutUris(string unsafeUri)
    {
        var errors = new ValidationErrorDictionary();

        ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: ["authorization_code"],
            redirectUris: ["https://client.example.com/callback"],
            postLogoutRedirectUris: [],
            corsOrigins: [],
            errors: errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            backChannelLogoutUri: unsafeUri);

        Assert.True(errors.HasErrors);
        Assert.Contains("Input.BackChannelLogoutUri", errors.Keys);
    }

    [Fact]
    public void ValidateAndNormalize_DevelopmentPolicy_AllowsLocalhostBackChannelLogoutUri()
    {
        var errors = new ValidationErrorDictionary();
        BackChannelLogoutPolicy devPolicy = BackChannelLogoutPolicy.Create(isDevelopmentOrTesting: true);

        NormalizedClientAuthentication result = ClientAuthenticationValidator.ValidateAndNormalize(
            grantTypes: ["authorization_code"],
            redirectUris: ["https://localhost:7203/signin-oidc"],
            postLogoutRedirectUris: [],
            corsOrigins: [],
            errors: errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            backChannelLogoutUri: " https://localhost:7203/backchannel-logout ",
            backChannelLogoutPolicy: devPolicy);

        Assert.False(errors.HasErrors);
        Assert.Equal("https://localhost:7203/backchannel-logout", result.BackChannelLogoutUri);
    }

    [Fact]
    public void ValidateAndNormalize_NullErrorsDictionary_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
            ClientAuthenticationValidator.ValidateAndNormalize(
                grantTypes: [],
                redirectUris: [],
                postLogoutRedirectUris: [],
                corsOrigins: [],
                errors: null!));
    }

    [Fact]
    public void NormalizeCorsOrigins_PreservesTrimmedInvalidOriginsAndFlagsInvalid()
    {
        List<string> normalized = ClientAuthenticationValidator.NormalizeCorsOrigins(
            [" https://example.com:443/ ", "https://example.com", " invalid-origin ", "INVALID-ORIGIN"],
            out bool hasInvalidOrigin);

        Assert.True(hasInvalidOrigin);
        Assert.Equal(["https://example.com", "invalid-origin"], normalized);
    }
}
