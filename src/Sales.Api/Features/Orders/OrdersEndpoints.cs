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
    public const int DefaultPageLimit = OrderStore.DefaultPageLimit;
    public const int MaxPageLimit = OrderStore.MaxPageLimit;
    public const string NextCursorHeaderName = CursorPaginationQueryValidator.NextCursorHeaderName;

    public static IServiceCollection AddOrdersFeature(this IServiceCollection services)
    {
        services.AddScoped<OrderStore>();
        return services;
    }

    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder endpoints)
    {
        RouteGroupBuilder group = endpoints
            .MapGroup("/api/v1/orders")
            .WithTags("Orders")
            .RequireAuthorization(SalesAuthPolicies.ApiScopePolicy);

        group.MapGet("/", ListOrdersAsync);
        group.MapGet("/{id:guid}", GetOrderByIdAsync);
        group.MapPost("/", CreateOrderAsync);

        return endpoints;
    }

    private static async Task<IResult> ListOrdersAsync(
        HttpContext httpContext,
        string? limit,
        string? cursor,
        ClaimsPrincipal user,
        OrderStore store,
        CancellationToken cancellationToken)
    {
        string? subjectId = GetSubjectId(user);
        if (subjectId is null)
            return Results.Unauthorized();

        Dictionary<string, string[]>? validationErrors = CursorPaginationQueryValidator.Validate(
            limit,
            cursor,
            DefaultPageLimit,
            MaxPageLimit,
            static value => OrderStore.TryParseCursor(value, out _),
            out int effectiveLimit);
        if (validationErrors is not null)
            return Results.ValidationProblem(validationErrors);

        bool isSysAdmin = user.IsInRole(SysAdminRole);
        OrderPage page = await store.ListForUserAsync(subjectId, isSysAdmin, effectiveLimit, cursor, cancellationToken);

        if (page.NextCursor is not null)
            httpContext.Response.Headers[NextCursorHeaderName] = page.NextCursor;

        return Results.Ok(page.Items);
    }

    private static async Task<IResult> GetOrderByIdAsync(
        Guid id,
        ClaimsPrincipal user,
        OrderStore store,
        CancellationToken cancellationToken)
    {
        string? subjectId = GetSubjectId(user);
        if (subjectId is null)
            return Results.Unauthorized();

        OrderSummary? order = await store.FindByIdAsync(id, cancellationToken);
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
        OrderStore store,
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

        OrderSummary created = await store.CreateAsync(
            subjectId,
            item.Id,
            item.Name,
            request.Quantity,
            item.UnitPrice,
            cancellationToken);
        return Results.Created($"/api/v1/orders/{created.Id}", created);
    }

    private static string? GetSubjectId(ClaimsPrincipal user)
    {
        string? sub = user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(sub) ? null : sub;
    }
}

public sealed record CreateOrderRequest(Guid CatalogItemId, int Quantity);
