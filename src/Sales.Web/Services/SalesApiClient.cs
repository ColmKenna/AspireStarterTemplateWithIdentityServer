using System.Runtime.CompilerServices;
using Microsoft.Extensions.Caching.Memory;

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

public sealed class SalesPublicApiClient(HttpClient httpClient, IMemoryCache? memoryCache = null)
{
    public const int DefaultCatalogPageLimit = 50;
    public const string NextCursorHeaderName = SalesApiClientHelper.NextCursorHeaderName;
    public static readonly TimeSpan ApiInfoCacheDuration = TimeSpan.FromMinutes(5);

    private static readonly object ApiInfoCacheKey = new();
    private static readonly ConditionalWeakTable<IMemoryCache, SemaphoreSlim> ApiInfoSingleFlightLocks = new();

    public Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> GetCatalogItemsAsync(CancellationToken cancellationToken) =>
        GetCatalogItemsAsync(DefaultCatalogPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> GetCatalogItemsAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.UnwrapItems(
            await GetCatalogPageAsync(limit, cursor, cancellationToken),
            static page => page.Items);

    public Task<ApiCallResult<CatalogPageDto>> GetCatalogPageAsync(
        int limit = DefaultCatalogPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.GetCursorPageAsync<CatalogItemDto, CatalogPageDto>(
            httpClient,
            "/api/v1/catalog/items",
            "Catalog API",
            limit,
            cursor,
            static (items, nextCursor) => new CatalogPageDto(items, nextCursor),
            cancellationToken);

    public async Task<ApiInfoDto?> GetApiInfoAsync(CancellationToken cancellationToken)
    {
        if (memoryCache is null)
            return await FetchApiInfoAsync(cancellationToken);

        if (memoryCache.TryGetValue(ApiInfoCacheKey, out ApiInfoDto? cached) && cached is not null)
            return cached;

        SemaphoreSlim gate = ApiInfoSingleFlightLocks.GetValue(memoryCache, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (memoryCache.TryGetValue(ApiInfoCacheKey, out cached) && cached is not null)
                return cached;

            ApiInfoDto? info = await FetchApiInfoAsync(cancellationToken);
            if (info is not null)
            {
                memoryCache.Set(
                    ApiInfoCacheKey,
                    info,
                    new MemoryCacheEntryOptions
                    {
                        AbsoluteExpirationRelativeToNow = ApiInfoCacheDuration
                    });
            }

            return info;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<ApiInfoDto?> FetchApiInfoAsync(CancellationToken cancellationToken)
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
    public const string NextCursorHeaderName = SalesApiClientHelper.NextCursorHeaderName;

    public Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(CancellationToken cancellationToken) =>
        GetOrdersAsync(DefaultOrdersPageLimit, cursor: null, cancellationToken);

    public async Task<ApiCallResult<IReadOnlyList<OrderDto>>> GetOrdersAsync(
        int limit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.UnwrapItems(
            await GetOrdersPageAsync(limit, cursor, cancellationToken),
            static page => page.Items);

    public Task<ApiCallResult<OrderPageDto>> GetOrdersPageAsync(
        int limit = DefaultOrdersPageLimit,
        string? cursor = null,
        CancellationToken cancellationToken = default) =>
        SalesApiClientHelper.GetCursorPageAsync<OrderDto, OrderPageDto>(
            httpClient,
            "/api/v1/orders",
            "Orders API",
            limit,
            cursor,
            static (items, nextCursor) => new OrderPageDto(items, nextCursor),
            cancellationToken);

    public Task<ApiCallResult<OrderDto>> CreateOrderAsync(CreateOrderDto request, CancellationToken cancellationToken) =>
        SalesApiClientHelper.ExecuteAsync(
            async () =>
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
            },
            fallbackValue: null,
            cancellationToken);
}

file static class SalesApiClientHelper
{
    public const string NextCursorHeaderName = "X-Next-Cursor";
    private const string UnreachableErrorMessage = "Sales.Api is currently unreachable.";
    private const string TimeoutErrorMessage = "Timed out contacting Sales.Api.";

    public static ApiCallResult<IReadOnlyList<TItem>> UnwrapItems<TItem, TPage>(
        ApiCallResult<TPage> pageResult,
        Func<TPage, IReadOnlyList<TItem>> getItems) =>
        new(
            pageResult.Succeeded,
            pageResult.Value is null ? [] : getItems(pageResult.Value) ?? [],
            pageResult.ErrorMessage);

    public static Task<ApiCallResult<TPage>> GetCursorPageAsync<TItem, TPage>(
        HttpClient httpClient,
        string endpointPath,
        string apiLabel,
        int limit,
        string? cursor,
        Func<IReadOnlyList<TItem>, string?, TPage> createPage,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        string requestUri = string.IsNullOrEmpty(cursor)
            ? $"{endpointPath}?limit={limit}"
            : $"{endpointPath}?limit={limit}&cursor={Uri.EscapeDataString(cursor)}";

        TPage emptyPage = createPage([], null);

        return ExecuteAsync(
            async () =>
            {
                using HttpResponseMessage response = await httpClient.GetAsync(requestUri, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    return new ApiCallResult<TPage>(
                        false,
                        emptyPage,
                        $"{apiLabel} returned HTTP {(int)response.StatusCode}.");

                List<TItem>? items = await response.Content.ReadFromJsonAsync<List<TItem>>(cancellationToken);
                string? nextCursor = response.Headers.TryGetValues(NextCursorHeaderName, out IEnumerable<string>? values)
                    ? values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))
                    : null;

                return new ApiCallResult<TPage>(true, createPage(items ?? [], nextCursor), null);
            },
            emptyPage,
            cancellationToken);
    }

    public static async Task<ApiCallResult<T>> ExecuteAsync<T>(
        Func<Task<ApiCallResult<T>>> operation,
        T? fallbackValue,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation();
        }
        catch (HttpRequestException)
        {
            return new ApiCallResult<T>(false, fallbackValue, UnreachableErrorMessage);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ApiCallResult<T>(false, fallbackValue, TimeoutErrorMessage);
        }
    }
}
