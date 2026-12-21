using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Claims;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.ResponseCompression;
using Sales.Spa.Bff;
using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
});

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "image/svg+xml"]);
});

builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
    options.Level = CompressionLevel.Optimal);

builder.Services.Configure<GzipCompressionProviderOptions>(options =>
    options.Level = CompressionLevel.Optimal);

string authority = builder.Configuration["Auth:Authority"] ?? "https://localhost:7201";
string clientId = builder.Configuration["Auth:ClientId"] ?? "sales-spa-bff";
string clientSecret = builder.Configuration["Auth:ClientSecret"] ?? string.Empty;

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.Cookie.Name = "Sales.Spa.Bff.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Events.OnRedirectToLogin = context =>
        {
            if (IsApiOrBffRequest(context.Request.Path))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            if (IsApiOrBffRequest(context.Request.Path))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }

            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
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

bool proxySpaDevServer = builder.Environment.IsDevelopment() &&
                         builder.Configuration.GetValue("SpaDevServer:Enabled", true);

const string SalesApiClusterId = "sales-api";
const string SpaClientClusterId = "spa-client";
// The one API route that forwards the user's access token; every other sales-api route is anonymous.
const string AuthenticatedApiRouteId = "api-route";

List<RouteConfig> routes =
[
    new RouteConfig
    {
        RouteId = "api-public-info-route",
        ClusterId = SalesApiClusterId,
        Order = 1,
        Match = new RouteMatch
        {
            Path = "/api/v1/info",
            Methods = ["GET"]
        }
    },
    new RouteConfig
    {
        RouteId = "api-public-catalog-items-route",
        ClusterId = SalesApiClusterId,
        Order = 1,
        Match = new RouteMatch
        {
            Path = "/api/v1/catalog/items",
            Methods = ["GET"]
        }
    },
    new RouteConfig
    {
        RouteId = "api-public-catalog-item-route",
        ClusterId = SalesApiClusterId,
        Order = 1,
        Match = new RouteMatch
        {
            Path = "/api/v1/catalog/items/{id}",
            Methods = ["GET"]
        }
    },
    new RouteConfig
    {
        RouteId = AuthenticatedApiRouteId,
        ClusterId = SalesApiClusterId,
        Order = 10,
        Match = new RouteMatch { Path = "/api/{**catch-all}" }
    }
];

List<ClusterConfig> clusters =
[
    new ClusterConfig
    {
        ClusterId = SalesApiClusterId,
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["default"] = new() { Address = "https+http://sales-api" }
        }
    }
];

if (proxySpaDevServer)
{
    routes.Add(new RouteConfig
    {
        RouteId = "spa-dev-route",
        ClusterId = SpaClientClusterId,
        Order = int.MaxValue,
        Match = new RouteMatch { Path = "/{**catch-all}" }
    });

    clusters.Add(new ClusterConfig
    {
        ClusterId = SpaClientClusterId,
        Destinations = new Dictionary<string, DestinationConfig>
        {
            ["default"] = new() { Address = "http://sales-spa-client" }
        }
    });
}

builder.Services
    .AddReverseProxy()
    .LoadFromMemory(routes, clusters)
    .AddServiceDiscoveryDestinationResolver()
    .AddTransforms(transformBuilderContext =>
    {
        if (!string.Equals(transformBuilderContext.Route.ClusterId, SalesApiClusterId, StringComparison.Ordinal))
            return;

        if (!string.Equals(transformBuilderContext.Route.RouteId, AuthenticatedApiRouteId, StringComparison.Ordinal))
        {
            transformBuilderContext.AddRequestTransform(transformContext =>
            {
                // Never forward the BFF session cookie or any Authorization header on public anonymous routes.
                transformContext.ProxyRequest.Headers.Remove("Cookie");
                transformContext.ProxyRequest.Headers.Remove("Authorization");
                return ValueTask.CompletedTask;
            });
            return;
        }

        transformBuilderContext.AddRequestTransform(async transformContext =>
        {
            // Never forward the BFF session cookie downstream to the API.
            transformContext.ProxyRequest.Headers.Remove("Cookie");

            if (transformContext.HttpContext.User.Identity?.IsAuthenticated == true)
            {
                IUserTokenManager tokenManager =
                    transformContext.HttpContext.RequestServices.GetRequiredService<IUserTokenManager>();

                TokenResult<UserToken> tokenResult = await tokenManager.GetAccessTokenAsync(
                    transformContext.HttpContext.User,
                    ct: transformContext.CancellationToken);

                if (tokenResult.Succeeded && !string.IsNullOrWhiteSpace(tokenResult.Token.AccessToken))
                    transformContext.ProxyRequest.Headers.Authorization =
                        new AuthenticationHeaderValue("Bearer", tokenResult.Token.AccessToken);
            }
        });
    });

WebApplication app = builder.Build();

if (!app.Environment.IsDevelopment())
    app.UseHsts();

app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    await next();
});

app.UseHttpsRedirection();

StaticFileOptions staticFileOptions = new()
{
    OnPrepareResponse = context =>
    {
        bool isHashedAsset = context.Context.Request.Path.StartsWithSegments(
            "/assets",
            StringComparison.OrdinalIgnoreCase);

        context.Context.Response.Headers.CacheControl = isHashedAsset
            ? "public, max-age=31536000, immutable"
            : "no-cache";
    }
};

if (!app.Environment.IsDevelopment())
{
    app.UseWhen(
        context => !IsApiOrBffRequest(context.Request.Path),
        branch =>
        {
            branch.UseResponseCompression();
            branch.UseDefaultFiles();
            branch.UseStaticFiles(staticFileOptions);
        });
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        string? csrfHeader = context.Request.Headers["X-CSRF"].FirstOrDefault();
        if (!string.Equals(csrfHeader, "1", StringComparison.Ordinal))
        {
            await Results.Problem(
                title: "Missing anti-CSRF header.",
                detail: "Requests to /api must include the 'X-CSRF: 1' header.",
                statusCode: StatusCodes.Status400BadRequest)
                .ExecuteAsync(context);
            return;
        }
    }

    await next();
});

app.MapGet("/bff/user", (HttpContext httpContext, IAntiforgery antiforgery) =>
    {
        AntiforgeryTokenSet tokens = antiforgery.GetAndStoreTokens(httpContext);
        httpContext.Response.Headers.CacheControl = "no-store";

        ClaimsPrincipal user = httpContext.User;
        bool isAuthenticated = user.Identity?.IsAuthenticated == true;
        string? sub = isAuthenticated
            ? user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
        string? name = isAuthenticated
            ? user.FindFirstValue("name") ?? user.Identity?.Name
            : null;
        string[] roles = isAuthenticated
            ? user.FindAll("role").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToArray()
            : [];

        return Results.Ok(new
        {
            isAuthenticated,
            sub,
            name,
            roles,
            loginUrl = "/bff/login",
            logoutUrl = "/bff/logout",
            csrfToken = tokens.RequestToken
        });
    })
    .AllowAnonymous();

app.MapGet("/bff/login", (string? returnUrl) =>
    {
        string safeReturnUrl = LocalUrlValidator.IsSafeLocalUrl(returnUrl) ? returnUrl! : "/";
        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = safeReturnUrl },
            [OpenIdConnectDefaults.AuthenticationScheme]);
    })
    .AllowAnonymous();

app.MapPost("/bff/logout", async (HttpContext httpContext, IAntiforgery antiforgery) =>
    {
        try
        {
            await antiforgery.ValidateRequestAsync(httpContext);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.Problem(
                title: "Invalid antiforgery token.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
    })
    .AllowAnonymous();

if (!app.Environment.IsDevelopment())
{
    app.MapFallbackToFile("index.html", staticFileOptions).AllowAnonymous();
}

app.MapReverseProxy();
app.MapDefaultEndpoints();

app.Run();

static bool IsApiOrBffRequest(PathString path) =>
    path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ||
    path.StartsWithSegments("/bff", StringComparison.OrdinalIgnoreCase);

namespace Sales.Spa.Bff
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesSpaBffEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesSpaBffEntryPoint;
}
