using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sales.Modules.Catalog.Contracts;
using Sales.Modules.Shared;

namespace Sales.Modules.Catalog;

/// <summary>
///     Catalog bounded-context module exposing product catalog read/write endpoints and
///     registering <see cref="ICatalogItemLookup" /> for sibling modules.
/// </summary>
public sealed class CatalogModule : ISalesModule
{
    public string Name => "Catalog";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<InMemoryCatalogStore>();
        services.AddSingleton<ICatalogItemLookup>(sp => sp.GetRequiredService<InMemoryCatalogStore>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/catalog")
            .WithTags("Catalog");

        group.MapGet("/items", (InMemoryCatalogStore store) => Results.Ok(store.List()))
            .AllowAnonymous();

        group.MapGet("/items/{id:guid}", async (Guid id, InMemoryCatalogStore store, CancellationToken cancellationToken) =>
            {
                CatalogItemSummary? item = await store.FindByIdAsync(id, cancellationToken);
                return item is null ? Results.NotFound() : Results.Ok(item);
            })
            .AllowAnonymous();

        group.MapPost("/items", (CreateCatalogItemRequest request, InMemoryCatalogStore store) =>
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
            })
            .RequireAuthorization(SalesAuthPolicies.AdminApiScopePolicy);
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

public sealed record CreateCatalogItemRequest(string Sku, string Name, decimal UnitPrice);
