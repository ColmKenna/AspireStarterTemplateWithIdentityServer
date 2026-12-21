using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

// Share one host per page test class while keeping each client's stub independent.
public sealed class AdminPageFactory<TService> : AdminWebFactory where TService : class
{
    private const string ClientKey = "X-Test-Client";
    private readonly ConcurrentDictionary<string, TService> _services = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpContextAccessor();
            services.AddScoped(sp =>
            {
                var context = sp.GetRequiredService<IHttpContextAccessor>().HttpContext;
                string? key = context?.Request.Headers[ClientKey].ToString();
                if (key is null || !_services.TryGetValue(key, out var service))
                    throw new InvalidOperationException($"Missing test client for {typeof(TService).Name}.");
                return service;
            });
        });
    }

    public HttpClient CreatePageClient(TService service, bool allowAutoRedirect = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = allowAutoRedirect });
        string key = Guid.NewGuid().ToString("N");
        _services[key] = service;
        client.DefaultRequestHeaders.Add(ClientKey, key);
        return client;
    }
}
