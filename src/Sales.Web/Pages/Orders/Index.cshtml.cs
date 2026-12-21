using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Sales.Web.Services;

namespace Sales.Web.Pages.Orders;

[Authorize]
public sealed class IndexModel(
    SalesPublicApiClient publicApiClient,
    SalesAuthorizedApiClient authorizedApiClient) : PageModel
{
    public IReadOnlyList<CatalogItemDto> CatalogItems { get; private set; } = [];
    public IReadOnlyList<OrderDto> Orders { get; private set; } = [];
    public string? ErrorMessage { get; private set; }
    public string? NextCatalogCursor { get; private set; }

    [BindProperty(SupportsGet = true)]
    public string? CatalogCursor { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [BindProperty]
    public Guid SelectedCatalogItemId { get; set; }

    [BindProperty]
    public int Quantity { get; set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadDataAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (SelectedCatalogItemId == Guid.Empty)
            ModelState.AddModelError(nameof(SelectedCatalogItemId), "Select a catalog item.");

        if (Quantity is < 1 or > 1000)
            ModelState.AddModelError(nameof(Quantity), "Quantity must be between 1 and 1000.");

        if (!ModelState.IsValid)
        {
            await LoadDataAsync(cancellationToken);
            return Page();
        }

        ApiCallResult<OrderDto> createResult = await authorizedApiClient.CreateOrderAsync(
            new CreateOrderDto(SelectedCatalogItemId, Quantity),
            cancellationToken);

        if (!createResult.Succeeded)
        {
            ErrorMessage = createResult.ErrorMessage;
            await LoadDataAsync(cancellationToken);
            return Page();
        }

        StatusMessage = $"Order {createResult.Value!.Id} created for {createResult.Value.ItemName}.";
        return RedirectToPage();
    }

    private async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        string? normalizedCatalogCursor = string.IsNullOrWhiteSpace(CatalogCursor) ? null : CatalogCursor;
        CatalogCursor = normalizedCatalogCursor;

        Task<ApiCallResult<CatalogPageDto>> catalogTask = publicApiClient.GetCatalogPageAsync(
            SalesPublicApiClient.DefaultCatalogPageLimit,
            normalizedCatalogCursor,
            cancellationToken);
        Task<ApiCallResult<IReadOnlyList<OrderDto>>> ordersTask = authorizedApiClient.GetOrdersAsync(cancellationToken);

        await Task.WhenAll(catalogTask, ordersTask);

        ApiCallResult<CatalogPageDto> catalogResult = await catalogTask;
        ApiCallResult<IReadOnlyList<OrderDto>> ordersResult = await ordersTask;

        CatalogItems = catalogResult.Value?.Items ?? [];
        NextCatalogCursor = catalogResult.Value?.NextCursor;
        Orders = ordersResult.Value ?? [];
        ErrorMessage ??= ordersResult.ErrorMessage ?? catalogResult.ErrorMessage;

        bool hasCatalogItemError = ModelState.TryGetValue(nameof(SelectedCatalogItemId), out var catalogItemState)
            && catalogItemState.Errors.Count > 0;

        if (!hasCatalogItemError && SelectedCatalogItemId == Guid.Empty && CatalogItems.Count > 0)
            SelectedCatalogItemId = CatalogItems[0].Id;
    }
}
