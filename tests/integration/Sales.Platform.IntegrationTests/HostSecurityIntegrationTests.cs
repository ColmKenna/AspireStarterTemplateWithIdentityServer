using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Sales.Api;
using Sales.Spa.Bff;
using Sales.Web;

namespace Sales.Platform.IntegrationTests;

/// <summary>
///     Verifies that <c>Sales.Web</c>, <c>Sales.Spa.Bff</c>, and <c>Sales.Api</c> enforce fail-closed
///     <c>AllowedHosts</c> validation outside <c>Development</c> and <c>Testing</c> and reject plain
///     HTTP requests with untrusted <c>Host</c> headers with <c>400 Bad Request</c> before
///     <c>UseHttpsRedirection()</c> runs.
/// </summary>
public sealed class HostSecurityIntegrationTests
{
    public static TheoryData<string, string?> InvalidAllowedHostsCases => new()
    {
        { "Production", null },
        { "Production", "" },
        { "Production", "   " },
        { "Production", "*" },
        { "Production", "sales.example.com;*" },
        { "Production", "*.example.com" },
        { "Staging", "" },
        { "Staging", "*" }
    };

    [Fact]
    public async Task SalesWeb_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<SalesWebEntryPoint>("/");

    [Fact]
    public async Task SalesSpaBff_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<SalesSpaBffEntryPoint>("/");

    [Fact]
    public async Task SalesApi_PlainHttpRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect() =>
        await AssertPlainHttpHostFilteringAsync<SalesApiEntryPoint>("/");

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task SalesWeb_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<SalesWebEntryPoint>(environmentName, allowedHosts);

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task SalesSpaBff_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<SalesSpaBffEntryPoint>(environmentName, allowedHosts);

    [Theory]
    [MemberData(nameof(InvalidAllowedHostsCases))]
    public async Task SalesApi_OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string? allowedHosts) =>
        await AssertStartupFailsForInvalidAllowedHostsAsync<SalesApiEntryPoint>(environmentName, allowedHosts);

    [Fact]
    public async Task SalesWeb_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<SalesWebEntryPoint>("web.example.com");

    [Fact]
    public async Task SalesSpaBff_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<SalesSpaBffEntryPoint>("app.example.com");

    [Fact]
    public async Task SalesApi_ProductionWithExplicitAllowedHosts_StartsAndRejectsUntrustedHost() =>
        await AssertProductionExplicitAllowedHostsAsync<SalesApiEntryPoint>("api.example.com");

    private static async Task AssertPlainHttpHostFilteringAsync<TEntryPoint>(string path)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                builder.ConfigureServices(services =>
                {
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });

        // Baseline: a trusted localhost plain-HTTP request redirects to https://localhost/.
        using (HttpResponseMessage trustedResponse = await client.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, trustedResponse.StatusCode);
            Assert.Equal($"https://localhost{path}", trustedResponse.Headers.Location?.ToString());
        }

        // Untrusted Host header must be rejected by HostFilteringMiddleware before UseHttpsRedirection.
        using var forgedRequest = new HttpRequestMessage(HttpMethod.Get, path);
        forgedRequest.Headers.Host = "example.com";

        using HttpResponseMessage forgedResponse = await client.SendAsync(forgedRequest);
        string body = await forgedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Null(forgedResponse.Headers.Location);
        Assert.DoesNotContain("example.com", body, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertStartupFailsForInvalidAllowedHostsAsync<TEntryPoint>(
        string environmentName,
        string? allowedHosts)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment(environmentName);
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                if (allowedHosts is not null)
                    builder.UseSetting("AllowedHosts", allowedHosts);
            });

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/");
        });

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    private static async Task AssertProductionExplicitAllowedHostsAsync<TEntryPoint>(string allowedHost)
        where TEntryPoint : class
    {
        await using WebApplicationFactory<TEntryPoint> factory = new WebApplicationFactory<TEntryPoint>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("SpaDevServer:Enabled", "false");
                builder.UseSqliteOrderingDatabase();
                builder.UseSetting("AllowedHosts", allowedHost);
                builder.ConfigureServices(services =>
                {
                    services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri($"http://{allowedHost}")
        });

        using (HttpResponseMessage trustedResponse = await client.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, trustedResponse.StatusCode);
            Assert.Equal($"https://{allowedHost}/", trustedResponse.Headers.Location?.ToString());
        }

        using var forgedRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        forgedRequest.Headers.Host = "example.com";

        using HttpResponseMessage forgedResponse = await client.SendAsync(forgedRequest);
        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Null(forgedResponse.Headers.Location);
    }
}
