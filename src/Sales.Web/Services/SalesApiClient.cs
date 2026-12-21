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

public sealed record CatalogPageDto(IReadOnlyList<CatalogItemDto> Items, string? NextCursor);

public sealed record OrderPageDto(IReadOnlyList<OrderDto> Items, string? NextCursor);

public sealed record ApiCallResult<T>(bool Succeeded, T? Value, string? ErrorMessage);

public sealed class SalesPublicApiClient(HttpClient httpClient)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = "X-Next-Cursor";

    public Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> GetCatalogItemsAsync(CancellationToken cancellationToken) =>
        GetCatalogItemsAsync(DefaultCatalogPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> GetCatalogItemsAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ApiCallResult<CatalogPageDto> pageResult = await GetCatalogPageAsync(limit, cursor, cancellationToken);
        return new ApiCallResult<IReadOnlyList<CatalogItemDto>>(
            pageResult.Succeeded,
            pageResult.Value?.Items ?? [],
            pageResult.ErrorMessage);
    }

    public async Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        string requestUri = string.IsNullOrEmpty(cursor)
            ? $"/api/v1/catalog/items?limit={limit}"
            : $"/api/v1/catalog/items?limit={limit}&cursor={Uri.EscapeDataString(cursor)}";

        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(requestUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiCallResult<CatalogPageDto>(
                    false,
                    new CatalogPageDto([], null),
                    $"Catalog API returned HTTP {(int)response.StatusCode}.");

            List<CatalogItemDto>? items = await response.Content.ReadFromJsonAsync<List<CatalogItemDto>>(cancellationToken);
            string? nextCursor = response.Headers.TryGetValues(NextCursorHeaderName, out IEnumerable<string>? values)
                ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                : null;

            return new ApiCallResult<CatalogPageDto>(true, new CatalogPageDto(items ?? [], nextCursor), null);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<CatalogPageDto>(false, new CatalogPageDto([], null), "Sales.Api is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<CatalogPageDto>(false, new CatalogPageDto([], null), "Timed out contacting Sales.Api.");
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
    public const int DefaultOrdersPageLimit = 50;
    public const string NextCursorHeaderName = "X-Next-Cursor";

    public Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken) =>
        GetOrdersAsync(DefaultOrdersPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ApiCallResult<OrderPageDto> pageResult = await GetOrdersPageAsync(limit, cursor, cancellationToken);
        return new ApiCallResult<IReadOnlyList<OrderDto>>(
            pageResult.Succeeded,
            pageResult.Value?.Items ?? [],
            pageResult.ErrorMessage);
    }

    public async Task<ApiCallResult<OrderPageDto>> GetOrdersPageAsync(
        int limit = DefaultOrdersPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        string requestUri = string.IsNullOrEmpty(cursor)
            ? $"/api/v1/orders?limit={limit}"
            : $"/api/v1/orders?limit={limit}&cursor={Uri.EscapeDataString(cursor)}";

        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(requestUri, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return new ApiCallResult<OrderPageDto>(
                    false,
                    new OrderPageDto([], null),
                    $"Orders API returned HTTP {(int)response.StatusCode}.");

            List<OrderDto>? orders = await response.Content.ReadFromJsonAsync<List<OrderDto>>(cancellationToken);
            string? nextCursor = response.Headers.TryGetValues(NextCursorHeaderName, out IEnumerable<string>? values)
                ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                : null;

            return new ApiCallResult<OrderPageDto>(true, new OrderPageDto(orders ?? [], nextCursor), null);
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<OrderPageDto>(false, new OrderPageDto([], null), "Sales.Api is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<OrderPageDto>(false, new OrderPageDto([], null), "Timed out contacting Sales.Api.");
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
