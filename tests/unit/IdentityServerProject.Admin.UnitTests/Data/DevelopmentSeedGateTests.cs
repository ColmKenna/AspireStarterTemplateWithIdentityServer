using IdentityServerProject.Data;
using Microsoft.Extensions.Configuration;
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

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    [InlineData("Testing")]
    public async Task Should_NotTouchDiOrConfiguration_When_SeedDevelopmentDataOutsideDevelopment(string environmentName)
    {
        IHostEnvironment environment = FakeEnvironment(environmentName);
        var services = new Mock<IServiceProvider>(MockBehavior.Strict);
        var configuration = new Mock<IConfiguration>(MockBehavior.Strict);

        await DevelopmentSeeder.SeedDevelopmentDataAsync(environment, services.Object, configuration.Object);

        services.VerifyNoOtherCalls();
        configuration.VerifyNoOtherCalls();
    }

    private static IHostEnvironment FakeEnvironment(string environmentName)
    {
        var environment = new Mock<IHostEnvironment>();
        environment.Setup(e => e.EnvironmentName).Returns(environmentName);
        return environment.Object;
    }
}
