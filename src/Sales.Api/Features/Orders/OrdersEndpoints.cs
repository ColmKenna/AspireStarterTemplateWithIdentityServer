using System.Globalization;
using System.Security.Claims;
using Sales.Api.Auth;
using Sales.Api.Features.Catalog;

namespace Sales.Api.Features.Orders;

/// <summary>
///     Orders feature service registrations and minimal API endpoints. Reads catalog items through
///     <see cref="ICatalogItemLookup" /> so the seam remains easy to split later.
/// </summary>
public static class OrdersEndpoints
{
    public const string SysAdminRole = SalesAuthPolicies.SysAdminRole;
    public const int MaxQuantity = 1000;
    public const int DefaultPageLimit = InMemoryOrderStore.DefaultPageLimit;
    public const int MaxPageLimit = InMemoryOrderStore.MaxPageLimit;
    public const string NextCursorHeaderName = "X-Next-Cursor";

    public static IServiceCollection AddOrdersFeature(this IServiceCollection services)
    {
        services.AddSingleton<InMemoryOrderStore>();
        return services;
    }

    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/orders")
            .WithTags("Orders")
            .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy);

        group.MapGet("/", ListOrders);
        group.MapGet("/{id:guid}", GetOrderById);
        group.MapPost("/", CreateOrderAsync);

        return endpoints;
    }

    private static IResult ListOrders(
        HttpContext httpContext,
        string? limit,
        string? cursor,
        ClaimsPrincipal user,
        InMemoryOrderStore store)
    {
        string? subjectId = GetSubjectId(user);
        if (subjectId is null)
            return Results.Unauthorized();

        Dictionary<string, string[]>? validationErrors = ValidateListQuery(limit, cursor, out int effectiveLimit);
        if (validationErrors is not null)
            return Results.ValidationProblem(validationErrors);

        bool isSysAdmin = user.IsInRole(SysAdminRole);
        OrderPage page = store.ListForUser(subjectId, isSysAdmin, effectiveLimit, cursor);

        if (page.NextCursor is not null)
            httpContext.Response.Headers[NextCursorHeaderName] = page.NextCursor;

        return Results.Ok(page.Items);
    }

    private static IResult GetOrderById(Guid id, ClaimsPrincipal user, InMemoryOrderStore store)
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
    }

    private static async Task<IResult> CreateOrderAsync(
        CreateOrderRequest request,
        ClaimsPrincipal user,
        ICatalogItemLookup catalogLookup,
        InMemoryOrderStore store,
        CancellationToken cancellationToken)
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
    }

    private static Dictionary<string, string[]>? ValidateListQuery(
        string? limit,
        string? cursor,
        out int effectiveLimit)
    {
        Dictionary<string, string[]>? validationErrors = null;
        effectiveLimit = DefaultPageLimit;

        if (limit is not null &&
            (!int.TryParse(limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out effectiveLimit) ||
             effectiveLimit is < 1 or > MaxPageLimit))
        {
            validationErrors ??= new Dictionary<string, string[]>();
            validationErrors["limit"] = [$"Limit must be an integer between 1 and {MaxPageLimit}."];
        }

        if (cursor is not null && !InMemoryOrderStore.TryParseCursor(cursor, out _))
        {
            validationErrors ??= new Dictionary<string, string[]>();
            validationErrors["cursor"] = ["Cursor is invalid."];
        }

        return validationErrors;
    }

    private static string? GetSubjectId(ClaimsPrincipal user)
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}

public sealed record CreateOrderRequest(Guid CatalogItemId, int Quantity);
