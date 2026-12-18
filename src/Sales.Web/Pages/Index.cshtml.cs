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

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Task<ApiCallResult<IReadOnlyList<CatalogItemDto>>> itemsTask = apiClient.GetCatalogItemsAsync(cancellationToken);
        Task<ApiInfoDto?> infoTask = apiClient.GetApiInfoAsync(cancellationToken);

        await Task.WhenAll(itemsTask, infoTask);

        ApiCallResult<IReadOnlyList<CatalogItemDto>> itemsResult = await itemsTask;
        Items = itemsResult.Value ?? [];
        ErrorMessage = itemsResult.ErrorMessage;
        ApiInfo = await infoTask;
    }
}
