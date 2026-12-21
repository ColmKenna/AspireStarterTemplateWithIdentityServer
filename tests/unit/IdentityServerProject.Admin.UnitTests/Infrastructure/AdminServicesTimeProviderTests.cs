using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public class AdminServicesTimeProviderTests
{
    [Fact]
    public void Should_RegisterSystemTimeProviderWithoutOverridingExistingRegistration_When_AddIdentityServerAdminServices()
    {
        var standaloneServices = new ServiceCollection();
        standaloneServices.AddIdentityServerAdminServices();
        using ServiceProvider standaloneProvider = standaloneServices.BuildServiceProvider();
        Assert.Same(TimeProvider.System, standaloneProvider.GetRequiredService<TimeProvider>());

        var customTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
        var overriddenServices = new ServiceCollection();
        overriddenServices.AddSingleton<TimeProvider>(customTime);
        overriddenServices.AddIdentityServerAdminServices();
        using ServiceProvider overriddenProvider = overriddenServices.BuildServiceProvider();
        Assert.Same(customTime, overriddenProvider.GetRequiredService<TimeProvider>());
    }
}
