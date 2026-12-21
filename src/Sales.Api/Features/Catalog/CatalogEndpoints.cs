using Sales.Api.Auth;

namespace Sales.Api.Features.Catalog;

/// <summary>
///     Catalog feature service registrations and minimal API endpoints.
/// </summary>
public static class CatalogEndpoints
{
    public const int DefaultPageLimit = InMemoryCatalogStore.DefaultPageLimit;
    public const int MaxPageLimit = InMemoryCatalogStore.MaxPageLimit;
    public const string NextCursorHeaderName = CursorPaginationQueryValidator.NextCursorHeaderName;

    public static IServiceCollection AddCatalogFeature(this IServiceCollection services)
    {
        services.AddSingleton<InMemoryCatalogStore>();
        services.AddSingleton<ICatalogItemLookup>(sp => sp.GetRequiredService<InMemoryCatalogStore>());
        return services;
    }

    public static IEndpointRouteBuilder MapCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/catalog")
            .WithTags("Catalog");

        group.MapGet("/items", ListCatalogItems).AllowAnonymous();
        group.MapGet("/items/{id:guid}", GetCatalogItemByIdAsync).AllowAnonymous();
        group.MapPost("/items", CreateCatalogItem)
            .RequireAuthorization(SalesAuthPolicies.AdminApiScopePolicy);

        return endpoints;
    }

    private static IResult ListCatalogItems(
        HttpContext httpContext,
        string? limit,
        string? cursor,
        InMemoryCatalogStore store)
    {
        Dictionary<string, string[]>? validationErrors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor,
            DefaultPageLimit,
            MaxPageLimit,
            static value => InMemoryCatalogStore.TryParseCursor(value, out _),
            out int effectiveLimit);

        if (validationErrors is not null)
            return Results.ValidationProblem(validationErrors);

        CatalogPage page = store.List(effectiveLimit, cursor);

        if (page.NextCursor is not null)
            httpContext.Response.Headers[NextCursorHeaderName] = page.NextCursor;

        return Results.Ok(page.Items);
    }

    private static async Task<IResult> GetCatalogItemByIdAsync(
        Guid id,
        InMemoryCatalogStore store,
        CancellationToken cancellationToken)
    {
        CatalogItemSummary? item = await store.FindByIdAsync(id, cancellationToken);
        return item is null ? Results.NotFound() : Results.Ok(item);
    }

    private static IResult CreateCatalogItem(CreateCatalogItemRequest request, InMemoryCatalogStore store)
    {
        Dictionary<string, string[]> errors = ValidateCreateRequest(request);
        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        CatalogCreateResult result = store.TryAdd(request.Sku, request.Name, request.UnitPrice);
        if (result.IsDuplicateSku)
            return Results.Problem(
                title: "Duplicate SKU.",
                detail: $"A catalog item with SKU '{result.ConflictingSku}' already exists.",
                statusCode: StatusCodes.Status409Conflict);

        return Results.Created($"/api/v1/catalog/items/{result.Item!.Id}", result.Item);
    }

    private static Dictionary<string, string[]> ValidateCreateRequest(CreateCatalogItemRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        string sku = request.Sku?.Trim() ?? string.Empty;
        string name = request.Name?.Trim() ?? string.Empty;

        if (sku.Length is 0 or > 32)
            errors[nameof(request.Sku)] = ["SKU must be between 1 and 32 characters."];

        if (name.Length is 0 or > 120)
            errors[nameof(request.Name)] = ["Name must be between 1 and 120 characters."];

        if (request.UnitPrice <= 0m)
            errors[nameof(request.UnitPrice)] = ["Unit price must be greater than zero."];

        return errors;
    }
}
