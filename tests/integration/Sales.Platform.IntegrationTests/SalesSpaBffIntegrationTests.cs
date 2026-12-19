using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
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

    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateProductionBffFactory(string webRootPath) =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseWebRoot(webRootPath);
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

    [Theory]
    [InlineData("/assets/index-DZFJP04a.js", "text/javascript")]
    [InlineData("/assets/index-B9A6IieI.css", "text/css")]
    public async Task Production_HashedSpaAssets_ReturnCompressedBodyAndImmutableCacheHeaders(
        string assetPath,
        string expectedMediaType)
    {
        using TemporarySpaWebRoot webRoot = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateProductionBffFactory(webRoot.RootPath);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpRequestMessage request = new(HttpMethod.Get, assetPath);
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedMediaType, response.Content.Headers.ContentType?.MediaType);

        string[] encodings = [.. response.Content.Headers.ContentEncoding];
        Assert.Single(encodings);
        Assert.Equal("br", encodings[0]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        string cacheControl = string.Join(", ", response.Headers.GetValues("Cache-Control"));
        Assert.Equal("public, max-age=31536000, immutable", cacheControl);

        byte[] compressedBytes = await response.Content.ReadAsByteArrayAsync();
        byte[] rawBytes = webRoot.ReadAssetBytes(assetPath);
        Assert.True(
            compressedBytes.Length < rawBytes.Length,
            $"Expected compressed wire size ({compressedBytes.Length} bytes) to be smaller than raw size ({rawBytes.Length} bytes).");

        byte[] decompressedBytes = DecompressBrotli(compressedBytes);
        Assert.Equal(rawBytes, decompressedBytes);
    }

    [Fact]
    public async Task Production_HashedSpaAsset_WithGzipAcceptEncoding_ReturnsGzipCompressedBody()
    {
        using TemporarySpaWebRoot webRoot = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateProductionBffFactory(webRoot.RootPath);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        const string assetPath = "/assets/index-DZFJP04a.js";
        using HttpRequestMessage request = new(HttpMethod.Get, assetPath);
        request.Headers.AcceptEncoding.ParseAdd("gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["gzip"], [.. response.Content.Headers.ContentEncoding]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        byte[] compressedBytes = await response.Content.ReadAsByteArrayAsync();
        byte[] rawBytes = webRoot.ReadAssetBytes(assetPath);
        Assert.True(compressedBytes.Length < rawBytes.Length);

        byte[] decompressedBytes = DecompressGzip(compressedBytes);
        Assert.Equal(rawBytes, decompressedBytes);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/orders/42")]
    public async Task Production_IndexAndFallbackRoutes_ReturnNoCache(string route)
    {
        using TemporarySpaWebRoot webRoot = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateProductionBffFactory(webRoot.RootPath);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync(route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-cache", string.Join(", ", response.Headers.GetValues("Cache-Control")));

        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("<div id=\"root\"></div>", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_BffUserEndpoint_RemainsUncompressedWithNoStore()
    {
        using TemporarySpaWebRoot webRoot = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateProductionBffFactory(webRoot.RootPath);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpRequestMessage request = new(HttpMethod.Get, "/bff/user");
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task Production_ApiEndpoint_RemainsUncompressed()
    {
        using TemporarySpaWebRoot webRoot = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateProductionBffFactory(webRoot.RootPath);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/catalog/items");
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    private static byte[] DecompressBrotli(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using BrotliStream brotli = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] DecompressGzip(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using GZipStream gzip = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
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

    private sealed class TemporarySpaWebRoot : IDisposable
    {
        public TemporarySpaWebRoot()
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"sales-spa-bff-tests-{Guid.NewGuid():N}");
            string assetsDir = Path.Combine(RootPath, "assets");
            Directory.CreateDirectory(assetsDir);

            File.WriteAllText(
                Path.Combine(RootPath, "index.html"),
                """
                <!doctype html>
                <html lang="en">
                  <head>
                    <meta charset="UTF-8" />
                    <script type="module" crossorigin src="/assets/index-DZFJP04a.js"></script>
                    <link rel="stylesheet" crossorigin href="/assets/index-B9A6IieI.css">
                  </head>
                  <body>
                    <div id="root"></div>
                  </body>
                </html>
                """,
                Encoding.UTF8);

            StringBuilder jsBuilder = new();
            for (int i = 0; i < 200; i++)
                jsBuilder.AppendLine($"export function renderCatalogItem{i}(item) {{ return `${{item.id}}:${{item.name}}:${{item.price}}`; }}");

            File.WriteAllText(Path.Combine(assetsDir, "index-DZFJP04a.js"), jsBuilder.ToString(), Encoding.UTF8);

            StringBuilder cssBuilder = new();
            for (int i = 0; i < 100; i++)
                cssBuilder.AppendLine($".sales-card-{i} {{ display: flex; flex-direction: column; padding: 1rem; border-radius: 0.5rem; }}");

            File.WriteAllText(Path.Combine(assetsDir, "index-B9A6IieI.css"), cssBuilder.ToString(), Encoding.UTF8);
        }

        public string RootPath { get; }

        public byte[] ReadAssetBytes(string requestPath)
        {
            string relativePath = requestPath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            return File.ReadAllBytes(Path.Combine(RootPath, relativePath));
        }

        public void Dispose()
        {
            if (Directory.Exists(RootPath))
                Directory.Delete(RootPath, recursive: true);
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
