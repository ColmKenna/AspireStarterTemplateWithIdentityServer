using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Sales.Platform.IntegrationTests;

/// <summary>Signs a request in from an <c>Authorization</c> value of <c>subject|scope|role+role</c>.</summary>
internal sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "TestBearer";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization.FirstOrDefault(), out AuthenticationHeaderValue? header) ||
            !string.Equals(header.Scheme, SchemeName, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(header.Parameter))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        string[] parts = header.Parameter.Split('|', 3);
        string sub = parts[0];
        string scope = parts.Length > 1 ? parts[1] : string.Empty;
        string rolesPart = parts.Length > 2 ? parts[2] : string.Empty;

        List<Claim> claims =
        [
            new Claim("name", sub),
            new Claim("scope", scope)
        ];

        if (sub.Length > 0) claims.Add(new Claim("sub", sub));

        foreach (string role in rolesPart.Split(['+', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            claims.Add(new Claim("role", role));

        var identity = new ClaimsIdentity(claims, SchemeName, nameType: "name", roleType: "role");

        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

internal static class TestAuthenticationExtensions
{
    public static IWebHostBuilder UseTestAuthentication(this IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services => services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            })
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { }));
}
