using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages;

[AllowAnonymous]
public sealed class IndexModel(SalesPublicApiClient apiClient) : PageModel
{
    public IReadOnlyList<CatalogItemDto> Items { get; private set; } = [];
    public ApiInfoDto? ApiInfo { get; private set; }
    public string? ErrorMessage { get; private set; }
    public string? CurrentCursor { get; private set; }
    public string? NextCursor { get; private set; }

    public async Task OnGetAsync(string? cursor, CancellationToken cancellationToken)
    {
        string? normalizedCursor = string.IsNullOrWhiteSpace(cursor) ? null : cursor;
        CurrentCursor = normalizedCursor;

        Task<ApiCallResult<CatalogPageDto>> itemsTask = apiClient.GetCatalogPageAsync(
            SalesPublicApiClient.DefaultCatalogPageLimit,
            normalizedCursor,
            cancellationToken);
        Task<ApiInfoDto?> infoTask = apiClient.GetApiInfoAsync(cancellationToken);

        await Task.WhenAll(itemsTask, infoTask);

        ApiCallResult<CatalogPageDto> itemsResult = await itemsTask;
        Items = itemsResult.Value?.Items ?? [];
        NextCursor = itemsResult.Value?.NextCursor;
        ErrorMessage = itemsResult.ErrorMessage;
        ApiInfo = await infoTask;
    }
}
