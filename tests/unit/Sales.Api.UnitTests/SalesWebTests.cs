using System.Net;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Sales.Web.Pages.Account;
using Sales.Web.Services;

namespace Sales.Api.UnitTests;

public class SalesWebTests
{
    [Theory]
    [InlineData("/Orders", "/Orders")]
    [InlineData(null, "/")]
    [InlineData("https://example.com", "/")]
    [InlineData("//example.com", "/")]
    public void Should_ChallengeWithLocalRedirect_When_Login(string? url, string expected)
    {
        var model = new LoginModel { Url = new UrlHelper(new ActionContext { RouteData = new Microsoft.AspNetCore.Routing.RouteData() }) };
        var result = Assert.IsType<ChallengeResult>(model.OnGet(url));
        Assert.Equal("OpenIdConnect", Assert.Single(result.AuthenticationSchemes));
        Assert.Equal(expected, result.Properties!.RedirectUri);
    }

    [Fact]
    public void Should_SignOutBothSchemesAndReturnHome_When_Logout()
    {
        var result = Assert.IsType<SignOutResult>(new LogoutModel().OnPost());
        Assert.Equal(["Cookies", "OpenIdConnect"], result.AuthenticationSchemes);
        Assert.Equal("/", result.Properties!.RedirectUri);
    }

    [Theory]
    [InlineData("unreachable", "Sales.Api is currently unreachable.")]
    [InlineData("timeout", "Timed out contacting Sales.Api.")]
    [InlineData("status", "HTTP 503")]
    public async Task Should_ReturnUsefulErrorsWithoutData_When_ApiFailures(string failure, string message)
    {
        using var http = Client(failure);
        var catalog = new SalesPublicApiClient(http);
        var orders = new SalesAuthorizedApiClient(http);
        Assert.Null(await catalog.GetApiInfoAsync(default));
        var items = await catalog.GetCatalogItemsAsync(default);
        Assert.False(items.Succeeded);
        Assert.Empty(items.Value!);
        Assert.Contains(message, items.ErrorMessage);
        var list = await orders.GetOrdersAsync(CancellationToken.None);
        Assert.False(list.Succeeded);
        Assert.Empty(list.Value!);
        Assert.Contains(message, list.ErrorMessage);
        var created = await orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), default);
        Assert.False(created.Succeeded);
        Assert.Null(created.Value);
        Assert.Contains(message, created.ErrorMessage);
    }

    [Fact]
    public async Task Should_ProduceEmptyListsAndNotConfirmAnOrder_When_NullPayload()
    {
        using var http = Client("null");
        var orders = new SalesAuthorizedApiClient(http);
        Assert.Empty((await new SalesPublicApiClient(http).GetCatalogItemsAsync(default)).Value!);
        Assert.Empty((await orders.GetOrdersAsync(CancellationToken.None)).Value!);
        var created = await orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), default);
        Assert.False(created.Succeeded);
        Assert.Equal("Sales.Api returned an empty order response.", created.ErrorMessage);
    }

    [Fact]
    public async Task Should_ReadNextCursorAndForwardQueryParameters_When_GetCatalogPageAsync()
    {
        string? capturedUri = null;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUri = request.RequestUri?.PathAndQuery;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"id":"11111111-1111-1111-1111-111111111101","sku":"SKU-100","name":"Starter","unitPrice":49.00}]""",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            response.Headers.Add(SalesPublicApiClient.NextCursorHeaderName, "cursor-token-2");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = new SalesPublicApiClient(http);
        ApiCallResult<CatalogPageDto> result = await client.GetCatalogPageAsync(limit: 25, cursor: "cursor-token-1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("/api/v1/catalog/items?limit=25&cursor=cursor-token-1", capturedUri);
        Assert.Single(result.Value!.Items);
        Assert.Equal("cursor-token-2", result.Value.NextCursor);
    }

    [Fact]
    public async Task Should_ReadNextCursorAndForwardQueryParameters_When_GetOrdersPageAsync()
    {
        string? capturedUri = null;
        using var http = new HttpClient(new DelegateHandler(request =>
        {
            capturedUri = request.RequestUri?.PathAndQuery;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """[{"id":"22222222-2222-2222-2222-222222222201","customerSubjectId":"sub-1","catalogItemId":"11111111-1111-1111-1111-111111111101","itemName":"Starter","quantity":2,"unitPrice":49.00,"totalPrice":98.00,"createdAtUtc":"2026-01-01T00:00:00Z"}]""",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
            response.Headers.Add(SalesAuthorizedApiClient.NextCursorHeaderName, "orders-cursor-2");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var client = new SalesAuthorizedApiClient(http);
        ApiCallResult<OrderPageDto> result = await client.GetOrdersPageAsync(limit: 25, cursor: "orders-cursor-1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("/api/v1/orders?limit=25&cursor=orders-cursor-1", capturedUri);
        Assert.Single(result.Value!.Items);
        Assert.Equal("orders-cursor-2", result.Value.NextCursor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Should_ThrowArgumentOutOfRangeException_When_PageLimitIsLessThanOne(int invalidLimit)
    {
        using var http = new HttpClient(new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = new SalesPublicApiClient(http);
        var orders = new SalesAuthorizedApiClient(http);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => catalog.GetCatalogPageAsync(limit: invalidLimit));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => orders.GetOrdersPageAsync(limit: invalidLimit));
    }

    [Fact]
    public async Task Should_ReturnNullNextCursor_When_NextCursorHeaderIsWhitespaceOnly()
    {
        using var http = new HttpClient(new DelegateHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
            };
            response.Headers.TryAddWithoutValidation(SalesPublicApiClient.NextCursorHeaderName, "   ");
            return response;
        }))
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = new SalesPublicApiClient(http);
        var orders = new SalesAuthorizedApiClient(http);

        ApiCallResult<CatalogPageDto> catalogResult = await catalog.GetCatalogPageAsync(limit: 10, cursor: null, CancellationToken.None);
        ApiCallResult<OrderPageDto> ordersResult = await orders.GetOrdersPageAsync(limit: 10, cursor: null, CancellationToken.None);

        Assert.True(catalogResult.Succeeded);
        Assert.Null(catalogResult.Value!.NextCursor);
        Assert.True(ordersResult.Succeeded);
        Assert.Null(ordersResult.Value!.NextCursor);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_CallerCancelsToken()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        using var http = new HttpClient(new CancellationHandler())
        {
            BaseAddress = new Uri("https://sales.test")
        };

        var catalog = new SalesPublicApiClient(http);
        var orders = new SalesAuthorizedApiClient(http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.GetCatalogPageAsync(limit: 10, cursor: null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orders.GetOrdersPageAsync(limit: 10, cursor: null, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => orders.CreateOrderAsync(new CreateOrderDto(Guid.NewGuid(), 1), cts.Token));
    }

    private static HttpClient Client(string failure) => new(new Handler(failure)) { BaseAddress = new Uri("https://sales.test") };

    private sealed class CancellationHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromCanceled<HttpResponseMessage>(cancellationToken);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class Handler(string failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            failure switch
            {
                "unreachable" => throw new HttpRequestException(),
                "timeout" => throw new TaskCanceledException(),
                "status" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") })
            };
    }
}
