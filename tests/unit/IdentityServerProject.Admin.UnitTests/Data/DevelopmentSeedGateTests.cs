using IdentityServerProject.Data;
using Microsoft.Extensions.Hosting;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Data;

public class DevelopmentSeedGateTests
{
    [Fact]
    public async Task Should_NotExecuteTheCallback_When_SeedIfDevelopmentWithNotDevelopment()
    {
        IHostEnvironment environment = FakeEnvironment(Environments.Production);

        bool executed = false;
        await DevelopmentSeeder.SeedIfDevelopmentAsync(environment, () =>
        {
            executed = true;
            return Task.CompletedTask;
        });

        Assert.False(executed);
    }

    [Fact]
    public async Task Should_ExecuteTheCallback_When_SeedIfDevelopmentWithDevelopment()
    {
        IHostEnvironment environment = FakeEnvironment(Environments.Development);

        bool executed = false;
        await DevelopmentSeeder.SeedIfDevelopmentAsync(environment, () =>
        {
            executed = true;
            return Task.CompletedTask;
        });

        Assert.True(executed);
    }

    private static IHostEnvironment FakeEnvironment(string environmentName)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.Setup(e => e.EnvironmentName).Returns(environmentName);
        return environment.Object;
    }
}
