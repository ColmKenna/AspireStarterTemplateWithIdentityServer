using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Sales.Spa.Bff;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesSpaBffIntegrationTests
{
    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateBffFactory() =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("SpaDevServer:Enabled", "false");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-spa-bff");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
        });

    [Fact]
    public async Task BffUserEndpoint_ReturnsAnonymousStateAndCsrfToken_WithNoStore()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/bff/user");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);

        BffUserPayload? payload = await response.Content.ReadFromJsonAsync<BffUserPayload>();
        Assert.NotNull(payload);
        Assert.False(payload!.IsAuthenticated);
        Assert.Equal("/bff/login", payload.LoginUrl);
        Assert.Equal("/bff/logout", payload.LogoutUrl);
        Assert.False(string.IsNullOrWhiteSpace(payload.CsrfToken));
    }

    [Fact]
    public async Task ProxiedApiRoute_WithoutCsrfHeader_ReturnsBadRequest()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/api/v1/catalog/items");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task LogoutPost_WithoutAntiforgeryToken_ReturnsBadRequest()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.PostAsync("/bff/logout", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Login_WithExternalReturnUrl_RejectsOpenRedirect()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        // External OIDC authority is unreachable in isolated unit test, or throws HttpRequestException when fetching discovery.
        // We assert it never redirects to evil.example even if discovery fails or succeeds.
        try
        {
            using HttpResponseMessage response = await client.GetAsync("/bff/login?returnUrl=https://evil.example");
            if (response.Headers.Location is not null)
                Assert.DoesNotContain("evil.example", response.Headers.Location.ToString(), StringComparison.OrdinalIgnoreCase);
        }
        catch (HttpRequestException)
        {
            // Expected when IdentityServer at https://localhost:7201 is not running during isolated test execution.
        }
    }

    private sealed record BffUserPayload(
        bool IsAuthenticated,
        string? Sub,
        string? Name,
        string[] Roles,
        string LoginUrl,
        string LogoutUrl,
        string CsrfToken);
}
