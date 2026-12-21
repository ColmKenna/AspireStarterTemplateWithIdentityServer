using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Sales.Api.Features.Catalog;
using Sales.Web;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesWebIntegrationTests
{
    private const string TestAuthScheme = "Test";
    private static readonly Guid SampleCatalogItemId = Guid.Parse("11111111-1111-1111-1111-111111111101");

    private static WebApplicationFactory<SalesWebEntryPoint> CreateWebFactory(bool authenticateUser = false, bool failOrder = false) =>
        new WebApplicationFactory<SalesWebEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("Auth:Authority", "https://localhost:7201");
            builder.UseSetting("Auth:ClientId", "sales-web");
            builder.UseSetting("Auth:ClientSecret", "test-secret");
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient<SalesPublicApiClient>(client =>
                    client.BaseAddress = new Uri("https://sales-api.test"))
                    .ConfigurePrimaryHttpMessageHandler(() => new StubCatalogHandler());

                if (!authenticateUser)
                {
                    services.AddAuthentication().AddCookie("TestChallenge", options => options.LoginPath = "/login");
                    services.PostConfigure<AuthenticationOptions>(options => options.DefaultChallengeScheme = "TestChallenge");
                }

                if (authenticateUser)
                {
                    services.AddAuthentication(TestAuthScheme)
                        .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthScheme, _ => { });

                    services.PostConfigure<AuthenticationOptions>(options =>
                    {
                        options.DefaultScheme = TestAuthScheme;
                        options.DefaultAuthenticateScheme = TestAuthScheme;
                        options.DefaultChallengeScheme = TestAuthScheme;
                    });

                    services.AddHttpClient<SalesAuthorizedApiClient>(client =>
                        client.BaseAddress = new Uri("https://sales-api.test"))
                        .ConfigureAdditionalHttpMessageHandlers((handlers, _) => handlers.Clear())
                        .ConfigurePrimaryHttpMessageHandler(() => new StubOrdersHandler(failOrder));
                }
            });
        });

    private static string ExtractAntiforgeryToken(string html)
    {
        Match match = Regex.Match(
            html,
            @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""",
            RegexOptions.IgnoreCase);
        Assert.True(match.Success, "Expected __RequestVerificationToken input in Orders page HTML.");
        return match.Groups[1].Value;
    }

    [Fact]
    public async Task Should_RenderCatalogItemsFromPublicApiClient_When_HomePage()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("SKU-100", html);
        Assert.Contains("Sales Starter Pack", html);
        Assert.Contains("Catalog, Orders", html);
    }

    [Fact]
    public async Task Should_RenderAccessibilityPrimitivesAndTableSemantics_When_HomePage()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<a class=\"skip-link\" href=\"#main-content\">Skip to main content</a>", html);
        Assert.Contains("<main id=\"main-content\" class=\"container main-content\" tabindex=\"-1\">", html);
        Assert.Contains("<nav class=\"nav-links\" aria-label=\"Primary\">", html);
        Assert.Matches(new Regex("<a[^>]*aria-current=\"page\"[^>]*>Catalog</a>"), html);
        Assert.DoesNotMatch(new Regex("<a[^>]*aria-current=\"page\"[^>]*>Orders</a>"), html);
        Assert.Contains("<caption class=\"sr-only\">Public catalog items</caption>", html);
        Assert.Contains("<th scope=\"col\">SKU</th>", html);
        Assert.Contains("<th scope=\"col\">Name</th>", html);
        Assert.Contains("<th scope=\"col\">Unit Price</th>", html);
    }

    [Fact]
    public async Task Should_RenderAccessibilityPrimitivesAndTableSemantics_When_OrdersPageWithAuthenticated()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser: true);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/Orders");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("<a class=\"skip-link\" href=\"#main-content\">Skip to main content</a>", html);
        Assert.Contains("<main id=\"main-content\" class=\"container main-content\" tabindex=\"-1\">", html);
        Assert.Contains("<nav class=\"nav-links\" aria-label=\"Primary\">", html);
        Assert.Matches(new Regex("<a[^>]*aria-current=\"page\"[^>]*>Orders</a>"), html);
        Assert.DoesNotMatch(new Regex("<a[^>]*aria-current=\"page\"[^>]*>Catalog</a>"), html);
        Assert.Contains("<caption class=\"sr-only\">Your orders</caption>", html);
        Assert.Contains("<th scope=\"col\">Item</th>", html);
        Assert.Contains("<th scope=\"col\">Quantity</th>", html);
        Assert.Contains("<th scope=\"col\">Total</th>", html);
        Assert.Contains("<th scope=\"col\">Created (UTC)</th>", html);
        Assert.Contains("Sales Starter Pack", html);
    }

    [Fact]
    public async Task Should_RequireAuthentication_When_OrdersPage()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/Orders");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/login?ReturnUrl=%2FOrders", response.Headers.Location?.PathAndQuery);
    }

    [Fact]
    public async Task Should_NotRenderValidationAlertOrAriaInvalid_When_OrdersPageInitialGet()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser: true);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync("/Orders");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("role=\"alert\"", html);
        Assert.DoesNotContain("validation-summary-errors", html);
        Assert.DoesNotContain("aria-invalid=\"true\"", html);
        Assert.DoesNotContain("aria-describedby=\"SelectedCatalogItemId-error\"", html);
        Assert.DoesNotContain("aria-describedby=\"Quantity-error\"", html);
    }

    [Fact]
    public async Task Should_RenderAccessibleValidationErrors_When_OrdersPageWithPostWithEmptyCatalogItemId()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser: true);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        string initialHtml = await client.GetStringAsync("/Orders");
        string token = ExtractAntiforgeryToken(initialHtml);

        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["SelectedCatalogItemId"] = Guid.Empty.ToString(),
            ["Quantity"] = "1"
        });

        using HttpResponseMessage response = await client.PostAsync("/Orders", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("validation-summary-errors", html);
        Assert.Contains("Select a catalog item.", html);
        Assert.Contains("id=\"SelectedCatalogItemId-error\"", html);
        Assert.Matches(@"<select[^>]*aria-invalid=""true""[^>]*aria-describedby=""SelectedCatalogItemId-error""", html);
        Assert.Contains($"<option value=\"{Guid.Empty}\" selected=\"selected\">Select a catalog item...</option>", html);
        Assert.DoesNotContain($"<option value=\"{SampleCatalogItemId}\" selected", html);
        Assert.DoesNotContain("aria-describedby=\"Quantity-error\"", html);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    public async Task Should_RenderAccessibleValidationErrors_When_OrdersPageWithPostWithOutOfRangeQuantity(string invalidQuantity)
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser: true);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        string initialHtml = await client.GetStringAsync("/Orders");
        string token = ExtractAntiforgeryToken(initialHtml);

        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["SelectedCatalogItemId"] = SampleCatalogItemId.ToString(),
            ["Quantity"] = invalidQuantity
        });

        using HttpResponseMessage response = await client.PostAsync("/Orders", form);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains("role=\"alert\"", html);
        Assert.Contains("validation-summary-errors", html);
        Assert.Contains("Quantity must be between 1 and 1000.", html);
        Assert.Contains("id=\"Quantity-error\"", html);
        Assert.Matches(@"<input[^>]*aria-invalid=""true""[^>]*aria-describedby=""Quantity-error""", html);
        Assert.DoesNotContain("aria-describedby=\"SelectedCatalogItemId-error\"", html);
    }
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            ClaimsIdentity identity = new(
            [
                new Claim("sub", "user-1"),
                new Claim("name", "Test User")
            ], TestAuthScheme, "name", "role");
            ClaimsPrincipal principal = new(identity);
            AuthenticationTicket ticket = new(principal, TestAuthScheme);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }


    private sealed class StubCatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/catalog/items")
            {
                CatalogItemSummary[] items =
                [
                    new(SampleCatalogItemId, "SKU-100", "Sales Starter Pack", 49.00m)
                ];
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(items)
                });
            }

            if (request.RequestUri?.AbsolutePath == "/api/v1/info")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        service = "Sales.Api",
                        architecture = "modular-monolith",
                        modules = new[] { "Catalog", "Orders" },
                        serverTimeUtc = DateTimeOffset.UtcNow
                    })
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private sealed class StubOrdersHandler(bool failOrder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/orders")
            {
                OrderDto[] orders =
                [
                    new(
                        Guid.Parse("22222222-2222-2222-2222-222222222201"),
                        "user-1",
                        Guid.Parse("11111111-1111-1111-1111-111111111101"),
                        "Sales Starter Pack",
                        2,
                        49.00m,
                        98.00m,
                        new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero))
                ];
                if (request.Method == HttpMethod.Post)
                    return Task.FromResult(failOrder
                        ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                        : new HttpResponseMessage(HttpStatusCode.Created) { Content = JsonContent.Create(orders[0]) });

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(orders)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_ShowCreationStatusOrUpstreamError_When_OrdersPost(bool failOrder)
    {
        await using var factory = CreateWebFactory(true, failOrder);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });
        string token = ExtractAntiforgeryToken(await client.GetStringAsync("/Orders"));
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["SelectedCatalogItemId"] = SampleCatalogItemId.ToString(),
            ["Quantity"] = "2"
        });
        using var response = await client.PostAsync("/Orders", form);
        if (failOrder)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains("Could not place order (HTTP 503).", await response.Content.ReadAsStringAsync());
            return;
        }

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Orders", response.Headers.Location?.OriginalString);
        Assert.Contains("Order 22222222-2222-2222-2222-222222222201 created for Sales Starter Pack.",
            await client.GetStringAsync(response.Headers.Location));
    }

    [Fact]
    public async Task Should_RenderBoundedCatalogPagesAndPaginationControls_When_CatalogHasNextCursor()
    {
        var handler = new PaginatedStubCatalogHandler();
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser: true)
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddHttpClient<SalesPublicApiClient>(client =>
                            client.BaseAddress = new Uri("https://sales-api.test"))
                        .ConfigurePrimaryHttpMessageHandler(() => handler);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        // Page 1 of /
        string homePage1Html = await client.GetStringAsync("/");
        Assert.Contains("SKU-100", homePage1Html);
        Assert.DoesNotContain("SKU-200", homePage1Html);
        Assert.Contains("aria-label=\"Catalog pagination\"", homePage1Html);
        Assert.Contains("cursor=page-2-token", homePage1Html);
        Assert.Contains("Next page", homePage1Html);
        Assert.DoesNotContain("First page", homePage1Html);

        // Page 2 of /
        string homePage2Html = await client.GetStringAsync("/?cursor=page-2-token");
        Assert.Contains("SKU-200", homePage2Html);
        Assert.DoesNotContain("SKU-100", homePage2Html);
        Assert.Contains("First page", homePage2Html);
        Assert.DoesNotContain("Next page", homePage2Html);

        // Page 1 of /Orders
        string ordersPage1Html = await client.GetStringAsync("/Orders");
        Assert.Contains("SKU-100", ordersPage1Html);
        Assert.DoesNotContain("SKU-200", ordersPage1Html);
        Assert.Contains("catalogCursor=page-2-token", ordersPage1Html);
        Assert.Contains("Next catalog page", ordersPage1Html);

        // Page 2 of /Orders
        string ordersPage2Html = await client.GetStringAsync("/Orders?catalogCursor=page-2-token");
        Assert.Contains("SKU-200", ordersPage2Html);
        Assert.DoesNotContain("SKU-100", ordersPage2Html);
        Assert.Contains("First catalog page", ordersPage2Html);
        Assert.DoesNotContain("Next catalog page", ordersPage2Html);
    }

    [Fact]
    public async Task Should_CacheApiInfoAcrossRepeatedAndPaginatedCatalogLoads_When_HomePageRequested()
    {
        var handler = new PaginatedStubCatalogHandler();
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory()
            .WithWebHostBuilder(builder =>
            {
                builder.ConfigureTestServices(services =>
                {
                    services.AddHttpClient<SalesPublicApiClient>(client =>
                            client.BaseAddress = new Uri("https://sales-api.test"))
                        .ConfigurePrimaryHttpMessageHandler(() => handler);
                });
            });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        string page1FirstLoad = await client.GetStringAsync("/");
        string page2FirstLoad = await client.GetStringAsync("/?cursor=page-2-token");
        string page1SecondLoad = await client.GetStringAsync("/");
        string page2SecondLoad = await client.GetStringAsync("/?cursor=page-2-token");

        Assert.Contains("SKU-100", page1FirstLoad);
        Assert.Contains("Catalog, Orders", page1FirstLoad);
        Assert.Contains("SKU-200", page2FirstLoad);
        Assert.Contains("Catalog, Orders", page2FirstLoad);
        Assert.Contains("SKU-100", page1SecondLoad);
        Assert.Contains("Catalog, Orders", page1SecondLoad);
        Assert.Contains("SKU-200", page2SecondLoad);
        Assert.Contains("Catalog, Orders", page2SecondLoad);

        Assert.Equal(4, handler.CatalogRequestCount);
        Assert.Equal(1, handler.InfoRequestCount);
    }

    private sealed class PaginatedStubCatalogHandler : HttpMessageHandler
    {
        private int _catalogRequestCount;
        private int _infoRequestCount;

        public int CatalogRequestCount => Volatile.Read(ref _catalogRequestCount);
        public int InfoRequestCount => Volatile.Read(ref _infoRequestCount);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/catalog/items")
            {
                Interlocked.Increment(ref _catalogRequestCount);
                string query = request.RequestUri.Query;
                if (query.Contains("cursor=page-2-token", StringComparison.Ordinal))
                {
                    CatalogItemSummary[] page2 =
                    [
                        new(Guid.Parse("11111111-1111-1111-1111-111111111102"), "SKU-200", "Sales Pro Seat", 149.00m)
                    ];
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(page2)
                    });
                }

                CatalogItemSummary[] page1 =
                [
                    new(SampleCatalogItemId, "SKU-100", "Sales Starter Pack", 49.00m)
                ];
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(page1)
                };
                response.Headers.Add(SalesPublicApiClient.NextCursorHeaderName, "page-2-token");
                return Task.FromResult(response);
            }

            if (request.RequestUri?.AbsolutePath == "/api/v1/info")
            {
                Interlocked.Increment(ref _infoRequestCount);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        service = "Sales.Api",
                        architecture = "modular-monolith",
                        modules = new[] { "Catalog", "Orders" },
                        serverTimeUtc = DateTimeOffset.UtcNow
                    })
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    [Theory]
    [InlineData("br, gzip", "br")]
    [InlineData("gzip", "gzip")]
    public async Task Should_ReturnCompressedSiteCssWithVaryHeaderAndReducedSize_When_AcceptEncodingIsSent(
        string acceptEncoding,
        string expectedEncoding)
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage rawResponse = await client.GetAsync("/css/site.css");
        Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
        byte[] rawBytes = await rawResponse.Content.ReadAsByteArrayAsync();
        Assert.True(rawBytes.Length >= 4_000, $"Unexpected raw site.css size: {rawBytes.Length} B");

        using HttpRequestMessage request = new(HttpMethod.Get, "/css/site.css");
        request.Headers.AcceptEncoding.ParseAdd(acceptEncoding);

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/css", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal([expectedEncoding], [.. response.Content.Headers.ContentEncoding]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        byte[] compressedBytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(
            compressedBytes.Length <= 2_000,
            $"Expected compressed site.css ({expectedEncoding}) <= 2 KB, got {compressedBytes.Length} B.");

        byte[] decompressedBytes = expectedEncoding == "br"
            ? DecompressBrotli(compressedBytes)
            : DecompressGzip(compressedBytes);
        Assert.Equal(rawBytes, decompressedBytes);
    }

    [Theory]
    [InlineData("/css/site.css?v=test-version-token", "public, max-age=31536000, immutable")]
    [InlineData("/css/site.css", "no-cache")]
    [InlineData("/css/site.css?v=", "no-cache")]
    [InlineData("/css/site.css?v=%20", "no-cache")]
    public async Task Should_SetVersionAwareCacheControl_When_RequestingSiteCss(
        string requestPath,
        string expectedCacheControl)
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpResponseMessage response = await client.GetAsync(requestPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedCacheControl, string.Join(", ", response.Headers.GetValues("Cache-Control")));
    }

    [Theory]
    [InlineData("/", false)]
    [InlineData("/Orders", true)]
    public async Task Should_KeepDynamicHtmlResponsesUncompressed_When_AcceptEncodingIsSent(
        string pagePath,
        bool authenticateUser)
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory(authenticateUser);
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        using HttpRequestMessage request = new(HttpMethod.Get, pagePath);
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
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
}
