using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace IdentityServerProject.Configuration;

public static class ExternalProviderExtensions
{
    public const string SectionName = "ExternalProviders";

    /// <summary>
    ///     Adds an OpenID Connect sign-in option for each entry in <c>ExternalProviders</c>. The entry's
    ///     name is stored with every linked account, so it must not change later. Register
    ///     <c>https://your-host/signin-{name}</c> as the redirect address with the provider.
    /// </summary>
    public static IServiceCollection AddExternalProviders(this IServiceCollection services, IConfiguration configuration)
    {
        AuthenticationBuilder authentication = services.AddAuthentication();

        foreach (IConfigurationSection provider in configuration.GetSection(SectionName).GetChildren())
        {
            string authority = configuration.Required($"{provider.Path}:Authority");
            string clientId = configuration.Required($"{provider.Path}:ClientId");
            string clientSecret = configuration.Required($"{provider.Path}:ClientSecret");

            authentication.AddOpenIdConnect(provider.Key, provider["DisplayName"] ?? provider.Key, options =>
            {
                options.SignInScheme = IdentityConstants.ExternalScheme;
                options.Authority = authority;
                options.ClientId = clientId;
                options.ClientSecret = clientSecret;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.CallbackPath = $"/signin-{provider.Key}";
                options.Scope.Add("email");
                options.MapInboundClaims = false;
                options.GetClaimsFromUserInfoEndpoint = true;
                options.ClaimActions.MapJsonKey("email_verified", "email_verified");

                // Without this, cancelling at the provider shows a server error. The page the user was
                // heading for finds no external sign-in and explains that it did not work.
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.Redirect(context.Properties?.RedirectUri ?? "/Account/Login");
                    return Task.CompletedTask;
                };
            });
        }

        return services;
    }
}
