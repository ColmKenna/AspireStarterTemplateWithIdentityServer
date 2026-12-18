using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Sales.Modules.Catalog;
using Sales.Modules.Orders;
using Sales.Modules.Shared;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

string authority = builder.Configuration["Auth:Authority"] ?? "https://localhost:7201";

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = authority;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidAudiences = ["api-resource"];
        options.TokenValidationParameters.NameClaimType = "name";
        options.TokenValidationParameters.RoleClaimType = "role";
    });

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();

    options.AddPolicy(SalesAuthPolicies.ApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => SalesAuthPolicies.HasRequiredScope(context.User)));

    options.AddPolicy(SalesAuthPolicies.AdminApiScopePolicy, policy =>
        policy
            .RequireAuthenticatedUser()
            .RequireRole(SalesAuthPolicies.SysAdminRole)
            .RequireAssertion(context => SalesAuthPolicies.HasRequiredScope(context.User)));
});

builder.Services.AddSalesModules(builder.Configuration, new CatalogModule(), new OrdersModule());

WebApplication app = builder.Build();

app.UseExceptionHandler();

app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    await next();
});

app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
    app.MapOpenApi().AllowAnonymous();

app.MapGet("/api/v1/info", (IReadOnlyList<ISalesModule> modules, TimeProvider timeProvider) => Results.Ok(new
    {
        service = "Sales.Api",
        architecture = "modular-monolith",
        modules = modules.Select(m => m.Name).ToArray(),
        serverTimeUtc = timeProvider.GetUtcNow()
    }))
    .AllowAnonymous()
    .WithTags("Platform");

app.MapGet("/api/v1/me", (ClaimsPrincipal user) =>
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        string? name = user.FindFirstValue("name") ?? user.Identity?.Name;
        string[] roles = user.FindAll("role").Select(c => c.Value).Distinct(StringComparer.Ordinal).ToArray();
        string[] scopes = user.FindAll("scope")
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return Results.Ok(new { sub, name, roles, scopes });
    })
    .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy)
    .WithTags("Platform");

app.MapSalesModules();
app.MapDefaultEndpoints();

app.Run();

namespace Sales.Api
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesApiEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesApiEntryPoint;
}
