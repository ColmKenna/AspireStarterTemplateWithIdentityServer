using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Sales.Modules.Shared;

/// <summary>
///     Registers and maps modular monolith bounded contexts into the host application.
/// </summary>
public static class ModuleRegistrationExtensions
{
    public static IServiceCollection AddSalesModules(
        this IServiceCollection services,
        IConfiguration configuration,
        params ISalesModule[] modules)
    {
        IReadOnlyList<ISalesModule> registered = modules.ToArray();
        services.AddSingleton(registered);

        foreach (ISalesModule module in registered)
            module.RegisterServices(services, configuration);

        return services;
    }

    public static IEndpointRouteBuilder MapSalesModules(this IEndpointRouteBuilder endpoints)
    {
        IReadOnlyList<ISalesModule> modules = endpoints.ServiceProvider.GetRequiredService<IReadOnlyList<ISalesModule>>();

        foreach (ISalesModule module in modules)
            module.MapEndpoints(endpoints);

        return endpoints;
    }
}
