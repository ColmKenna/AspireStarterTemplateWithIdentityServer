using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Sales.Api.UnitTests;

public sealed class OidcClientAuthenticationExtensionsTests
{
    [Fact]
    public void Should_ApplyDefaultAuthorityClientIdSecretAndOidcOptions_When_AuthConfigMissing()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();

        builder.AddOidcClientAuthentication("sales-web", "Sales.Web.Auth");

        using ServiceProvider provider = builder.Services.BuildServiceProvider();

        AuthenticationOptions authOptions = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
        Assert.Equal(CookieAuthenticationDefaults.AuthenticationScheme, authOptions.DefaultScheme);
        Assert.Equal(OpenIdConnectDefaults.AuthenticationScheme, authOptions.DefaultChallengeScheme);

        CookieAuthenticationOptions cookieOptions = provider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);
        Assert.Equal("Sales.Web.Auth", cookieOptions.Cookie.Name);
        Assert.True(cookieOptions.Cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookieOptions.Cookie.SameSite);
        Assert.Equal(CookieSecurePolicy.Always, cookieOptions.Cookie.SecurePolicy);

        OpenIdConnectOptions oidcOptions = provider
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);
        Assert.Equal("https://localhost:7201", oidcOptions.Authority);
        Assert.Equal("sales-web", oidcOptions.ClientId);
        Assert.Equal(string.Empty, oidcOptions.ClientSecret);
        Assert.Equal("code", oidcOptions.ResponseType);
        Assert.True(oidcOptions.UsePkce);
        Assert.True(oidcOptions.SaveTokens);
        Assert.True(oidcOptions.GetClaimsFromUserInfoEndpoint);
        Assert.False(oidcOptions.MapInboundClaims);
        Assert.Equal(CookieAuthenticationDefaults.AuthenticationScheme, oidcOptions.SignInScheme);
        Assert.Equal(["openid", "profile", "email", "roles", "api", "offline_access"], oidcOptions.Scope);
        Assert.Equal("name", oidcOptions.TokenValidationParameters.NameClaimType);
        Assert.Equal("role", oidcOptions.TokenValidationParameters.RoleClaimType);

        Assert.Contains(builder.Services, descriptor => descriptor.ServiceType == typeof(IUserTokenManager));
    }

    [Fact]
    public void Should_UseConfiguredAuthorityClientIdAndClientSecret_When_AuthConfigProvided()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Authority"] = "https://id.example.com",
            ["Auth:ClientId"] = "custom-client",
            ["Auth:ClientSecret"] = "super-secret"
        });

        builder.AddOidcClientAuthentication("sales-spa-bff", "Sales.Spa.Bff.Auth");

        using ServiceProvider provider = builder.Services.BuildServiceProvider();
        OpenIdConnectOptions oidcOptions = provider
            .GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>()
            .Get(OpenIdConnectDefaults.AuthenticationScheme);

        Assert.Equal("https://id.example.com", oidcOptions.Authority);
        Assert.Equal("custom-client", oidcOptions.ClientId);
        Assert.Equal("super-secret", oidcOptions.ClientSecret);
    }

    [Fact]
    public async Task Should_InvokeConfigureCookieCallbackAfterBaseCookieFlags_When_CallbackProvided()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Configuration.Sources.Clear();

        string? seenCookieName = null;
        bool? seenHttpOnly = null;
        SameSiteMode? seenSameSite = null;
        CookieSecurePolicy? seenSecurePolicy = null;

        builder.AddOidcClientAuthentication("sales-spa-bff", "Sales.Spa.Bff.Auth", options =>
        {
            seenCookieName = options.Cookie.Name;
            seenHttpOnly = options.Cookie.HttpOnly;
            seenSameSite = options.Cookie.SameSite;
            seenSecurePolicy = options.Cookie.SecurePolicy;

            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        using ServiceProvider provider = builder.Services.BuildServiceProvider();
        CookieAuthenticationOptions cookieOptions = provider
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(CookieAuthenticationDefaults.AuthenticationScheme);

        Assert.Equal("Sales.Spa.Bff.Auth", seenCookieName);
        Assert.True(seenHttpOnly);
        Assert.Equal(SameSiteMode.Lax, seenSameSite);
        Assert.Equal(CookieSecurePolicy.Always, seenSecurePolicy);

        Assert.Equal("Sales.Spa.Bff.Auth", cookieOptions.Cookie.Name);
        Assert.True(cookieOptions.Cookie.HttpOnly);
        Assert.Equal(SameSiteMode.Lax, cookieOptions.Cookie.SameSite);
        Assert.Equal(CookieSecurePolicy.Always, cookieOptions.Cookie.SecurePolicy);

        DefaultHttpContext loginHttpContext = new();
        AuthenticationScheme scheme = new(
            CookieAuthenticationDefaults.AuthenticationScheme,
            CookieAuthenticationDefaults.AuthenticationScheme,
            typeof(CookieAuthenticationHandler));
        RedirectContext<CookieAuthenticationOptions> loginRedirectContext = new(
            loginHttpContext,
            scheme,
            cookieOptions,
            new AuthenticationProperties(),
            "/Account/Login");

        await cookieOptions.Events.OnRedirectToLogin(loginRedirectContext);
        Assert.Equal(StatusCodes.Status401Unauthorized, loginHttpContext.Response.StatusCode);

        DefaultHttpContext accessDeniedHttpContext = new();
        RedirectContext<CookieAuthenticationOptions> accessDeniedRedirectContext = new(
            accessDeniedHttpContext,
            scheme,
            cookieOptions,
            new AuthenticationProperties(),
            "/Account/AccessDenied");

        await cookieOptions.Events.OnRedirectToAccessDenied(accessDeniedRedirectContext);
        Assert.Equal(StatusCodes.Status403Forbidden, accessDeniedHttpContext.Response.StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_Throw_When_DefaultClientIdIsNullOrWhitespace(string? defaultClientId)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();

        Assert.ThrowsAny<ArgumentException>(() =>
            builder.AddOidcClientAuthentication(defaultClientId!, "Sales.Web.Auth"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Should_Throw_When_CookieNameIsNullOrWhitespace(string? cookieName)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();

        Assert.ThrowsAny<ArgumentException>(() =>
            builder.AddOidcClientAuthentication("sales-web", cookieName!));
    }
}
