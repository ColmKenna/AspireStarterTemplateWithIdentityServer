using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("orders")]
    [InlineData("https://evil.example")]
    [InlineData("http://evil.example/path")]
    [InlineData("javascript:alert(1)")]
    [InlineData("//example.com")]
    [InlineData("///example.com")]
    [InlineData("/\\example.com")]
    [InlineData("/\t/example.com")]
    [InlineData("/\r/example.com")]
    [InlineData("/\n/example.com")]
    [InlineData("/\0/example.com")]
    [InlineData("/\x7F/example.com")]
    [InlineData("/orders\t")]
    [InlineData("/orders\r\nLocation: https://evil.example")]
    [InlineData("/orders?q=\x1F")]
    public void IsSafeLocalUrl_RejectsUnsafeOrControlCharacterUrls(string? returnUrl)
    {
        Assert.False(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders")]
    [InlineData("/orders?page=2#top")]
    [InlineData("/orders?q=hello%20world&next=%2Fcheckout")]
    public void IsSafeLocalUrl_AcceptsValidLocalUrls(string returnUrl)
    {
        Assert.True(LocalUrlValidator.IsSafeLocalUrl(returnUrl));
    }

    [Theory]
    [InlineData("/bff/login?returnUrl=/%09/example.com", "/")]
    [InlineData("/bff/login?returnUrl=/%0D/example.com", "/")]
    [InlineData("/bff/login?returnUrl=/%0A/example.com", "/")]
    [InlineData("/bff/login?returnUrl=//example.com", "/")]
    [InlineData("/bff/login?returnUrl=/\\example.com", "/")]
    [InlineData("/bff/login?returnUrl=https://evil.example", "/")]
    [InlineData("/bff/login?returnUrl=/", "/")]
    [InlineData("/bff/login?returnUrl=/orders", "/orders")]
    [InlineData("/bff/login?returnUrl=%2Forders%3Fpage%3D2%23top", "/orders?page=2#top")]
    public async Task Login_SanitizesReturnUrlBeforeIssuingChallenge(string requestUri, string expectedRedirectUri)
    {
        CapturingAuthenticationService authService = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IAuthenticationService>();
                services.AddSingleton<IAuthenticationService>(authService);
            }));

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync(requestUri);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(expectedRedirectUri, authService.LastChallengeRedirectUri);
    }

    private sealed class CapturingAuthenticationService : IAuthenticationService
    {
        public string? LastChallengeRedirectUri { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) =>
            Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            LastChallengeRedirectUri = properties?.RedirectUri;
            context.Response.StatusCode = StatusCodes.Status302Found;
            return Task.CompletedTask;
        }

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) =>
            Task.CompletedTask;

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) =>
            Task.CompletedTask;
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
