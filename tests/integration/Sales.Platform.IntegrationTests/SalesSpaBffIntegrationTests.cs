using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using Duende.AccessTokenManagement;
using Duende.AccessTokenManagement.OpenIdConnect;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sales.Spa.Bff;
using Yarp.ReverseProxy.Forwarder;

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

    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateAuthenticatedProxyBffFactory(
        SpyUserTokenManager tokenManager,
        CapturingForwarderHttpHandler downstreamHandler) =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("SpaDevServer:Enabled", "false");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-spa-bff");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
            builder.UseSetting("services:sales-api:https:0", "https://sales-api.test");
            builder.ConfigureTestServices(services =>
            {
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestBffAuthHandler.SchemeName;
                        options.DefaultChallengeScheme = TestBffAuthHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestBffAuthHandler>(TestBffAuthHandler.SchemeName, _ => { });

                services.RemoveAll<IUserTokenManager>();
                services.AddSingleton<IUserTokenManager>(tokenManager);

                services.RemoveAll<IForwarderHttpClientFactory>();
                services.AddSingleton<IForwarderHttpClientFactory>(
                    new CapturingForwarderHttpClientFactory(downstreamHandler));
            });
        });

    private static WebApplicationFactory<SalesSpaBffEntryPoint> CreateProductionBffFactory(string webRootPath) =>
        new WebApplicationFactory<SalesSpaBffEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseWebRoot(webRootPath);
            builder.UseSetting("AllowedHosts", "localhost");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-spa-bff");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
        });

    [Fact]
    public async Task Should_ReturnAnonymousStateAndCsrfTokenWithNoStore_When_BffUserEndpoint()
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
    public async Task Should_ReturnBadRequest_When_ProxiedApiRouteWithoutCsrfHeader()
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
    public async Task Should_ReturnBadRequest_When_LogoutPostWithoutAntiforgeryToken()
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
    public async Task Should_SanitizeReturnUrlBeforeIssuingChallenge_When_Login(string requestUri, string expectedRedirectUri)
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

    [Fact]
    public async Task Should_SkipTokenLookupAndStripAuthAndCookieHeaders_When_AuthenticatedUserWithPublicReadRoutes()
    {
        var tokenManager = new SpyUserTokenManager();
        var downstreamHandler = new CapturingForwarderHttpHandler();

        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateAuthenticatedProxyBffFactory(tokenManager, downstreamHandler);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        string itemId = Guid.Parse("11111111-1111-1111-1111-111111111101").ToString();
        string[] publicPaths =
        [
            "/api/v1/catalog/items",
            $"/api/v1/catalog/items/{itemId}",
            "/api/v1/info"
        ];

        foreach (string path in publicPaths)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-CSRF", "1");
            request.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "inbound-client-token");

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            Assert.Equal(0, tokenManager.GetAccessTokenCallCount);

            CapturedDownstreamRequest captured = Assert.Single(downstreamHandler.DrainRequests());
            Assert.Equal(HttpMethod.Get, captured.Method);
            Assert.Equal(path, captured.Path);
            Assert.Null(captured.Authorization);
            Assert.False(captured.HasCookieHeader);
        }
    }

    [Fact]
    public async Task Should_InvokeTokenLookupAndAttachBearerWithoutCookie_When_AuthenticatedUserWithProtectedRoutes()
    {
        var tokenManager = new SpyUserTokenManager();
        var downstreamHandler = new CapturingForwarderHttpHandler();

        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateAuthenticatedProxyBffFactory(tokenManager, downstreamHandler);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        (HttpMethod Method, string Path, HttpContent? Content)[] protectedRequests =
        [
            (HttpMethod.Post, "/api/v1/catalog/items", JsonContent.Create(new { Sku = "SKU-900", Name = "Widget", UnitPrice = 19.99m })),
            (HttpMethod.Get, "/api/v1/me", null),
            (HttpMethod.Get, "/api/v1/orders", null)
        ];

        int expectedCalls = 0;
        foreach ((HttpMethod method, string path, HttpContent? content) in protectedRequests)
        {
            using var request = new HttpRequestMessage(method, path) { Content = content };
            request.Headers.Add("X-CSRF", "1");
            request.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "inbound-client-token");

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            expectedCalls++;
            Assert.Equal(expectedCalls, tokenManager.GetAccessTokenCallCount);

            CapturedDownstreamRequest captured = Assert.Single(downstreamHandler.DrainRequests());
            Assert.Equal(method, captured.Method);
            Assert.Equal(path, captured.Path);
            Assert.NotNull(captured.Authorization);
            Assert.Equal("Bearer", captured.Authorization!.Scheme);
            Assert.Equal(SpyUserTokenManager.IssuedAccessToken, captured.Authorization.Parameter);
            Assert.False(captured.HasCookieHeader);
        }
    }

    [Theory]
    [InlineData("/assets/index-DZFJP04a.js", "text/javascript")]
    [InlineData("/assets/index-B9A6IieI.css", "text/css")]
    public async Task Should_ReturnCompressedBodyAndImmutableCacheHeaders_When_ProductionHashedSpaAssets(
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
    public async Task Should_ReturnGzipCompressedBody_When_ProductionHashedSpaAssetWithGzipAcceptEncoding()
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
    public async Task Should_ReturnNoCache_When_ProductionIndexAndFallbackRoutes(string route)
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
    public async Task Should_RemainUncompressedWithNoStore_When_ProductionWithBffUserEndpoint()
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
    public async Task Should_RemainUncompressed_When_ProductionWithApiEndpoint()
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

    [Fact]
    public async Task Should_BypassAuthenticationForStaticFilesWhileAuthenticatingBffAndProtectingApi_When_Production()
    {
        using TemporarySpaWebRoot webRoot = new();
        CapturingAuthenticationService authService = new();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateProductionBffFactory(webRoot.RootPath).WithWebHostBuilder(builder =>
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

        (string Path, string ExpectedMediaType, string ExpectedCacheControl)[] staticRequests =
        [
            ("/", "text/html", "no-cache"),
            ("/index.html", "text/html", "no-cache"),
            ("/assets/index-DZFJP04a.js", "text/javascript", "public, max-age=31536000, immutable"),
            ("/assets/index-B9A6IieI.css", "text/css", "public, max-age=31536000, immutable")
        ];

        foreach ((string path, string expectedMediaType, string expectedCacheControl) in staticRequests)
        {
            using HttpRequestMessage request = new(HttpMethod.Get, path);
            request.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
            request.Headers.AcceptEncoding.ParseAdd("br, gzip");

            using HttpResponseMessage response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expectedMediaType, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(["br"], [.. response.Content.Headers.ContentEncoding]);
            Assert.Equal(expectedCacheControl, string.Join(", ", response.Headers.GetValues("Cache-Control")));
            Assert.Equal("nosniff", string.Join(", ", response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal("SAMEORIGIN", string.Join(", ", response.Headers.GetValues("X-Frame-Options")));
            Assert.Equal("strict-origin-when-cross-origin", string.Join(", ", response.Headers.GetValues("Referrer-Policy")));
        }

        Assert.Equal(0, authService.AuthenticateCallCount);

        using HttpRequestMessage bffRequest = new(HttpMethod.Get, "/bff/user");
        bffRequest.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
        bffRequest.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage bffResponse = await client.SendAsync(bffRequest);
        Assert.Equal(HttpStatusCode.OK, bffResponse.StatusCode);
        Assert.True(bffResponse.Headers.CacheControl?.NoStore);
        Assert.Empty(bffResponse.Content.Headers.ContentEncoding);
        Assert.True(authService.AuthenticateCallCount > 0);

        using HttpRequestMessage apiRequest = new(HttpMethod.Get, "/api/v1/catalog/items");
        apiRequest.Headers.Add("Cookie", "Sales.Spa.Bff.Auth=fake-session-cookie");
        apiRequest.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage apiResponse = await client.SendAsync(apiRequest);
        Assert.Equal(HttpStatusCode.BadRequest, apiResponse.StatusCode);
        Assert.Empty(apiResponse.Content.Headers.ContentEncoding);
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
        private int _authenticateCallCount;

        public int AuthenticateCallCount => Volatile.Read(ref _authenticateCallCount);
        public List<string?> SignedOut { get; } = [];
        public string? LastChallengeRedirectUri { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme)
        {
            Interlocked.Increment(ref _authenticateCallCount);
            return Task.FromResult(AuthenticateResult.NoResult());
        }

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

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            Assert.Equal("/", properties?.RedirectUri);
            SignedOut.Add(scheme);
            return Task.CompletedTask;
        }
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

    private sealed record CapturedDownstreamRequest(
        HttpMethod Method,
        string Path,
        AuthenticationHeaderValue? Authorization,
        bool HasCookieHeader);

    private sealed class SpyUserTokenManager : IUserTokenManager
    {
        public bool FailLookup { get; init; }
        public const string IssuedAccessToken = "test-access-token";

        private int _getAccessTokenCallCount;

        public int GetAccessTokenCallCount => Volatile.Read(ref _getAccessTokenCallCount);

        public Task<TokenResult<UserToken>> GetAccessTokenAsync(
            ClaimsPrincipal user,
            UserTokenRequestParameters? parameters = null,
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _getAccessTokenCallCount);
            if (FailLookup) return Task.FromResult<TokenResult<UserToken>>(TokenResult.Failure("unavailable", "No token"));

            UserToken token = new()
            {
                AccessToken = AccessToken.Parse(IssuedAccessToken),
                AccessTokenType = AccessTokenType.Parse("Bearer"),
                ClientId = ClientId.Parse("sales-spa-bff"),
                Expiration = DateTimeOffset.UtcNow.AddHours(1)
            };

            return Task.FromResult(TokenResult.Success(token));
        }

        public Task RevokeRefreshTokenAsync(
            ClaimsPrincipal user,
            UserTokenRequestParameters? parameters = null,
            CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed class TestBffAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "TestBffAuth";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.ContainsKey("X-Test-Anonymous"))
                return Task.FromResult(AuthenticateResult.NoResult());
            ClaimsIdentity identity = new(
                [
                    new Claim("sub", "alice"),
                    new Claim("name", "Alice")
                ],
                SchemeName);

            AuthenticationTicket ticket = new(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class CapturingForwarderHttpClientFactory(CapturingForwarderHttpHandler handler) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) =>
            new(handler, disposeHandler: false);
    }

    private sealed class CapturingForwarderHttpHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<CapturedDownstreamRequest> _requests = new();

        public IReadOnlyList<CapturedDownstreamRequest> DrainRequests()
        {
            List<CapturedDownstreamRequest> drained = [];
            while (_requests.TryDequeue(out CapturedDownstreamRequest? item))
                drained.Add(item);

            return drained;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _requests.Enqueue(new CapturedDownstreamRequest(
                request.Method,
                request.RequestUri?.AbsolutePath ?? string.Empty,
                request.Headers.Authorization,
                request.Headers.Contains("Cookie")));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { ok = true })
            });
        }
    }

    [Fact]
    public async Task Should_ReturnUserAndCsrfToken_When_AuthenticatedSession()
    {
        await using var factory = CreateAuthenticatedProxyBffFactory(new(), new());
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var user = await client.GetFromJsonAsync<BffUserPayload>("/bff/user");
        Assert.True(user!.IsAuthenticated);
        Assert.Equal("alice", user.Sub);
        Assert.Equal("Alice", user.Name);
        Assert.NotEmpty(user.CsrfToken);
    }

    [Fact]
    public async Task Should_SignOutCookiesAndOidc_When_LogoutWithValidAntiforgery()
    {
        var auth = new CapturingAuthenticationService();
        await using var root = CreateBffFactory();
        await using var factory = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IAuthenticationService>(auth)));
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var session = await client.GetFromJsonAsync<BffUserPayload>("/bff/user");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/bff/logout");
        request.Headers.Add("X-CSRF-TOKEN", session!.CsrfToken);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Cookies", "OpenIdConnect"], auth.SignedOut);
    }

    [Theory]
    [InlineData("/api/v1/orders", 401, 403)]
    [InlineData("/bff/user", 401, 403)]
    [InlineData("/orders", 302, 302)]
    public async Task Should_RedirectOnlyHtmlRequests_When_CookieChallenges(string path, int login, int denied)
    {
        await using var factory = CreateBffFactory();
        foreach (bool forbid in new[] { false, true })
        {
            using var scope = factory.Services.CreateScope();
            var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
            context.Request.Path = path;
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("localhost");
            if (forbid) await context.ForbidAsync("Cookies");
            else await context.ChallengeAsync("Cookies");
            Assert.Equal(forbid ? denied : login, context.Response.StatusCode);
            Assert.Equal(login == 302, context.Response.Headers.ContainsKey("Location"));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_NotAttachCredentials_When_ProxyWithoutToken(bool anonymous)
    {
        var manager = new SpyUserTokenManager { FailLookup = true };
        var downstream = new CapturingForwarderHttpHandler();
        await using var factory = CreateAuthenticatedProxyBffFactory(manager, downstream);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
        request.Headers.Add("X-CSRF", "1");
        request.Headers.Add("Cookie", "session=test");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "inbound-client-token");
        if (anonymous) request.Headers.Add("X-Test-Anonymous", "1");
        using var response = await client.SendAsync(request);
        if (anonymous)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, manager.GetAccessTokenCallCount);
            Assert.Empty(downstream.DrainRequests());
            return;
        }

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, manager.GetAccessTokenCallCount);
        var captured = Assert.Single(downstream.DrainRequests());
        Assert.Null(captured.Authorization);
        Assert.False(captured.HasCookieHeader);
    }

    [Fact]
    public async Task Should_ReturnUnauthorizedWithoutRedirect_When_AnonymousProtectedApiRequestWithDefaultAuthSchemes()
    {
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory = CreateBffFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/orders");
        request.Headers.Add("X-CSRF", "1");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.False(response.Headers.Contains("Location"));
    }

    [Fact]
    public async Task Should_ProxyAnonymousPublicGetAndShortCircuitAnonymousNonGet_When_PublicCatalogPath()
    {
        var manager = new SpyUserTokenManager();
        var downstream = new CapturingForwarderHttpHandler();
        await using WebApplicationFactory<SalesSpaBffEntryPoint> factory =
            CreateAuthenticatedProxyBffFactory(manager, downstream);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7204"),
            AllowAutoRedirect = false
        });

        using var getRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog/items");
        getRequest.Headers.Add("X-CSRF", "1");
        getRequest.Headers.Add("X-Test-Anonymous", "1");
        using HttpResponseMessage getResponse = await client.SendAsync(getRequest);
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.Equal(0, manager.GetAccessTokenCallCount);
        CapturedDownstreamRequest captured = Assert.Single(downstream.DrainRequests());
        Assert.Equal(HttpMethod.Get, captured.Method);
        Assert.Equal("/api/v1/catalog/items", captured.Path);

        using var postRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/catalog/items")
        {
            Content = JsonContent.Create(new { Sku = "SKU-901", Name = "Widget", UnitPrice = 9.99m })
        };
        postRequest.Headers.Add("X-CSRF", "1");
        postRequest.Headers.Add("X-Test-Anonymous", "1");
        using HttpResponseMessage postResponse = await client.SendAsync(postRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, postResponse.StatusCode);
        Assert.Equal(0, manager.GetAccessTokenCallCount);
        Assert.Empty(downstream.DrainRequests());
    }
}
