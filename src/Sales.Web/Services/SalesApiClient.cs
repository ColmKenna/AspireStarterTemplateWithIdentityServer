using System.Net.Http.Json;

namespace Sales.Web.Services;

public sealed record CatalogItemDto(Guid Id, string Sku, string Name, decimal UnitPrice);

public sealed record OrderDto(
    Guid Id,
    string CustomerSubjectId,
    Guid CatalogItemId,
    string ItemName,
    int Quantity,
    decimal UnitPrice,
    decimal TotalPrice,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateOrderDto(Guid CatalogItemId, int Quantity);

public sealed record ApiInfoDto(string Service, string Architecture, string[] Modules, DateTimeOffset ServerTimeUtc);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage);

public sealed class SalesPublicApiClient(HttpClient httpClient)
{
    public async Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> GetCatalogItemsAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync("/api/v1/catalog/items", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiCallResult<IReadOnlyList<CatalogItemDto>>(
                    false,
                    [],
                    $"Catalog API returned HTTP {(int)response.StatusCode}.");

            List<CatalogItemDto>? items = await response.Content.ReadFromJsonAsync<List<CatalogItemDto>>(cancellationToken);
            return new ApiCallResult<IReadOnlyList<CatalogItemDto>>(true, items ?? [], null);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<IReadOnlyList<CatalogItemDto>>(false, [], "Sales.Api is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<IReadOnlyList<CatalogItemDto>>(false, [], "Timed out contacting Sales.Api.");
        }
    }

    public async Task<ApiInfoDto?> GetApiInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync("/api/v1/info", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return null;

            return await response.Content.ReadFromJsonAsync<ApiInfoDto>(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

public sealed class SalesAuthorizedApiClient(HttpClient httpClient)
{
    public async Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync("/api/v1/orders", cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiCallResult<IReadOnlyList<OrderDto>>(
                    false,
                    [],
                    $"Orders API returned HTTP {(int)response.StatusCode}.");

            List<OrderDto>? orders = await response.Content.ReadFromJsonAsync<List<OrderDto>>(cancellationToken);
            return new ApiCallResult<IReadOnlyList<OrderDto>>(true, orders ?? [], null);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<IReadOnlyList<OrderDto>>(false, [], "Sales.Api is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<IReadOnlyList<OrderDto>>(false, [], "Timed out contacting Sales.Api.");
        }
    }

    public async Task<ApiCallResult<OrderDto>> CreateOrderAsync(CreateOrderDto request, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await httpClient.PostAsJsonAsync("/api/v1/orders", request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiCallResult<OrderDto>(
                    false,
                    null,
                    $"Could not place order (HTTP {(int)response.StatusCode}).");

            OrderDto? created = await response.Content.ReadFromJsonAsync<OrderDto>(cancellationToken);
            return created is null
                ? new ApiCallResult<OrderDto>(false, null, "Sales.Api returned an empty order response.")
                : new ApiCallResult<OrderDto>(true, created, null);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<OrderDto>(false, null, "Sales.Api is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<OrderDto>(false, null, "Timed out contacting Sales.Api.");
        }
    }
}
