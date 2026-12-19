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
using Sales.Modules.Catalog.Contracts;
using Sales.Web;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesWebIntegrationTests
{
    private const string TestAuthScheme = "Test";
    private static readonly Guid SampleCatalogItemId = Guid.Parse("11111111-1111-1111-1111-111111111101");

    private static WebApplicationFactory<SalesWebEntryPoint> CreateWebFactory(bool authenticateUser = false) =>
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
                        .ConfigurePrimaryHttpMessageHandler(() => new StubOrdersHandler());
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
    public async Task HomePage_RendersCatalogItemsFromPublicApiClient()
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
    public async Task HomePage_RendersAccessibilityPrimitivesAndTableSemantics()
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
    public async Task OrdersPage_WhenAuthenticated_RendersAccessibilityPrimitivesAndTableSemantics()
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
    public async Task OrdersPage_RequiresAuthentication()
    {
        await using WebApplicationFactory<SalesWebEntryPoint> factory = CreateWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7203"),
            AllowAutoRedirect = false
        });

        try
        {
            using HttpResponseMessage response = await client.GetAsync("/Orders");
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
        catch (HttpRequestException)
        {
            // Challenge attempted to fetch OIDC discovery metadata from IdentityServer when it is offline.
        }
    }

    [Fact]
    public async Task OrdersPage_InitialGet_DoesNotRenderValidationAlertOrAriaInvalid()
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
    public async Task OrdersPage_PostWithEmptyCatalogItemId_RendersAccessibleValidationErrors()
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
    public async Task OrdersPage_PostWithOutOfRangeQuantity_RendersAccessibleValidationErrors(string invalidQuantity)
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

    private sealed class StubOrdersHandler : HttpMessageHandler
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
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(orders)
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
