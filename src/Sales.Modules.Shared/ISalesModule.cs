using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Sales.Modules.Shared;

/// <summary>
///     Contract implemented by each bounded-context module inside the <c>Sales.Api</c> modular monolith.
/// </summary>
public interface ISalesModule
{
    string Name { get; }

    void RegisterServices(IServiceCollection services, IConfiguration configuration);

    void MapEndpoints(IEndpointRouteBuilder endpoints);
}
