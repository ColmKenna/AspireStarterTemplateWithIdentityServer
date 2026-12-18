using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sales.Modules.Catalog.Contracts;
using Sales.Modules.Shared;

namespace Sales.Modules.Orders;

/// <summary>
///     Orders bounded-context module. Communicates with Catalog strictly through
///     <see cref="ICatalogItemLookup" /> so it can be extracted into a separate service later.
/// </summary>
public sealed class OrdersModule : ISalesModule
{
    public const string SysAdminRole = SalesAuthPolicies.SysAdminRole;
    public const int MaxQuantity = 1000;

    public string Name => "Orders";

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<InMemoryOrderStore>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/orders")
            .WithTags("Orders")
            .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy);

        group.MapGet("/", (ClaimsPrincipal user, InMemoryOrderStore store) =>
        {
            string? subjectId = GetSubjectId(user);
            if (subjectId is null)
                return Results.Unauthorized();

            bool isSysAdmin = user.IsInRole(SysAdminRole);
            return Results.Ok(store.ListForUser(subjectId, isSysAdmin));
        });

        group.MapGet("/{id:guid}", (Guid id, ClaimsPrincipal user, InMemoryOrderStore store) =>
        {
            string? subjectId = GetSubjectId(user);
            if (subjectId is null)
                return Results.Unauthorized();

            OrderSummary? order = store.FindById(id);
            if (order is null)
                return Results.NotFound();

            if (!user.IsInRole(SysAdminRole) &&
                !string.Equals(order.CustomerSubjectId, subjectId, StringComparison.Ordinal))
                return Results.Forbid();

            return Results.Ok(order);
        });

        group.MapPost("/", async (
            CreateOrderRequest request,
            ClaimsPrincipal user,
            ICatalogItemLookup catalogLookup,
            InMemoryOrderStore store,
            CancellationToken cancellationToken) =>
        {
            string? subjectId = GetSubjectId(user);
            if (subjectId is null)
                return Results.Unauthorized();

            if (request.Quantity is < 1 or > MaxQuantity)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.Quantity)] = [$"Quantity must be between 1 and {MaxQuantity}."]
                });

            CatalogItemSummary? item = await catalogLookup.FindByIdAsync(request.CatalogItemId, cancellationToken);
            if (item is null)
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(request.CatalogItemId)] = [$"Catalog item '{request.CatalogItemId}' was not found."]
                });

            OrderSummary created = store.Create(subjectId, item.Id, item.Name, request.Quantity, item.UnitPrice);
            return Results.Created($"/api/v1/orders/{created.Id}", created);
        });
    }

    private static string? GetSubjectId(ClaimsPrincipal user)
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}

public sealed record CreateOrderRequest(Guid CatalogItemId, int Quantity);
