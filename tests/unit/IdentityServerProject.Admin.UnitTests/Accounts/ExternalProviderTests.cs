using IdentityServerProject.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.UnitTests.Accounts;

public sealed class ExternalProviderTests
{
    [Fact]
    public async Task Should_RegisterEachProviderAgainstTheExternalCookie()
    {
        using ServiceProvider services = Build(new()
        {
            ["ExternalProviders:contoso:DisplayName"] = "Contoso",
            ["ExternalProviders:contoso:Authority"] = "https://login.contoso.example",
            ["ExternalProviders:contoso:ClientId"] = "client",
            ["ExternalProviders:contoso:ClientSecret"] = "secret"
        });

        AuthenticationScheme? scheme = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync("contoso");
        OpenIdConnectOptions options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("contoso");

        Assert.Equal("Contoso", scheme!.DisplayName);
        Assert.Equal(IdentityConstants.ExternalScheme, options.SignInScheme);
        Assert.Equal("/signin-contoso", options.CallbackPath);
        Assert.Equal("code", options.ResponseType);
        Assert.True(options.UsePkce);
        Assert.Contains("email", options.Scope);
    }

    [Fact]
    public async Task Should_ReturnToTheApplication_When_UserCancelsAtTheProvider()
    {
        using ServiceProvider services = Build(new()
        {
            ["ExternalProviders:contoso:DisplayName"] = "Contoso",
            ["ExternalProviders:contoso:Authority"] = "https://login.contoso.example",
            ["ExternalProviders:contoso:ClientId"] = "client",
            ["ExternalProviders:contoso:ClientSecret"] = "secret"
        });
        OpenIdConnectOptions options = services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("contoso");
        var httpContext = new DefaultHttpContext();
        var failure = new RemoteFailureContext(
            httpContext,
            new AuthenticationScheme("contoso", "Contoso", typeof(OpenIdConnectHandler)),
            options,
            new AuthenticationFailureException("access_denied"))
        {
            Properties = new AuthenticationProperties { RedirectUri = "/Account/ExternalLogin?handler=Callback" }
        };

        await options.Events.RemoteFailure(failure);

        Assert.True(failure.Result!.Handled);
        Assert.Equal("/Account/ExternalLogin?handler=Callback", httpContext.Response.Headers.Location);
    }

    [Theory]
    [InlineData("Authority")]
    [InlineData("ClientId")]
    [InlineData("ClientSecret")]
    public void Should_NameTheMissingSetting(string missing)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ExternalProviders:contoso:Authority"] = "https://login.contoso.example",
            ["ExternalProviders:contoso:ClientId"] = "client",
            ["ExternalProviders:contoso:ClientSecret"] = "secret"
        };
        settings.Remove($"ExternalProviders:contoso:{missing}");
        settings["ExternalProviders:contoso:DisplayName"] = "Contoso";

        var error = Assert.Throws<InvalidOperationException>(() => Build(settings));
        Assert.Contains($"ExternalProviders:contoso:{missing}", error.Message);
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings) =>
        new ServiceCollection()
            .AddLogging()
            .AddDataProtection().Services
            .AddExternalProviders(new ConfigurationBuilder().AddInMemoryCollection(settings).Build())
            .BuildServiceProvider();
}
