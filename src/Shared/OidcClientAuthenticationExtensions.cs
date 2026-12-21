using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Microsoft.Extensions.Hosting;

/// <summary>
///     Shared OpenID Connect, cookie authentication, and access token management registration
///     compile-linked into OIDC web hosts.
/// </summary>
internal static class OidcClientAuthenticationExtensions
{
    private const string DefaultAuthority = "https://localhost:7201";

    /// <summary>
    ///     Configures cookie authentication, OpenID Connect authorization code flow with PKCE,
    ///     and Duende OIDC access token management for a web host.
    /// </summary>
    public static WebApplicationBuilder AddOidcClientAuthentication(
        this WebApplicationBuilder builder,
        string defaultClientId,
        string cookieName,
        Action<CookieAuthenticationOptions>? configureCookie = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultClientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(cookieName);

        string authority = builder.Configuration["Auth:Authority"] ?? DefaultAuthority;
        string clientId = builder.Configuration["Auth:ClientId"] ?? defaultClientId;
        string clientSecret = builder.Configuration["Auth:ClientSecret"] ?? string.Empty;

        builder.Services
            .AddAuthentication(options =>
            {
                options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
            })
            .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
            {
                options.Cookie.Name = cookieName;
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                configureCookie?.Invoke(options);
            })
            .AddOpenIdConnect(OpenIdConnectDefaults.AuthenticationScheme, options =>
            {
                options.Authority = authority;
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                options.ResponseType = "code";
                options.UsePkce = true;
                options.SaveTokens = true;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.MapInboundClaims = false;
                options.SignInScheme = CookieAuthenticationDefaults.AuthenticationScheme;

                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.Scope.Add("email");
                options.Scope.Add("roles");
                options.Scope.Add("api");
                options.Scope.Add("offline_access");

                options.TokenValidationParameters.NameClaimType = "name";
                options.TokenValidationParameters.RoleClaimType = "role";
            });

        builder.Services.AddOpenIdConnectAccessTokenManagement();

        return builder;
    }
}
