using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Sales.Modules.Catalog.Contracts;
using Sales.Web;
using Sales.Web.Services;

namespace Sales.Platform.IntegrationTests;

public sealed class SalesWebIntegrationTests
{
    private static WebApplicationFactory<SalesWebEntryPoint> CreateWebFactory() =>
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
            });
        });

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

    private sealed class StubCatalogHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/v1/catalog/items")
            {
                CatalogItemSummary[] items =
                [
                    new(Guid.Parse("11111111-1111-1111-1111-111111111101"), "SKU-100", "Sales Starter Pack", 49.00m)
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
}
