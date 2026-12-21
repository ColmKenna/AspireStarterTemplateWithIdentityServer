using Microsoft.Extensions.Configuration;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public class SeedClientSpecTests
{
    [Fact]
    public void Should_ReturnNoClients_When_NoneAreConfigured() =>
        Assert.Empty(SeedClientSpec.FromConfiguration(Build()));

    [Fact]
    public void Should_ReadEachConfiguredClient_When_SectionHasClients()
    {
        IReadOnlyList<SeedClientSpec> clients = SeedClientSpec.FromConfiguration(Build(
            ("Seed:Clients:web:DisplayName", "Example Web"),
            ("Seed:Clients:web:Uri", "https://localhost:5001"),
            ("Seed:Clients:web:Secret", "web-secret"),
            ("Seed:Clients:unnamed:Uri", "https://localhost:5002"),
            ("Seed:Clients:unnamed:Secret", "unnamed-secret")));

        Assert.Equal(2, clients.Count);
        SeedClientSpec web = Assert.Single(clients, c => c.ClientId == "web");
        Assert.Equal("Example Web", web.ClientName);
        Assert.Equal("https://localhost:5001", web.Uri.ToString());
        Assert.Equal("web-secret", web.Secret);
        Assert.Equal("unnamed", Assert.Single(clients, c => c.ClientId == "unnamed").ClientName);
    }

    [Theory]
    [InlineData("Uri", "Secret", "a-secret")]
    [InlineData("Secret", "Uri", "https://localhost:5001")]
    public void Should_NameTheMissingKey_When_AClientIsIncomplete(string missing, string present, string value)
    {
        IConfiguration configuration = Build(($"Seed:Clients:web:{present}", value));

        var exception = Assert.Throws<InvalidOperationException>(
            () => SeedClientSpec.FromConfiguration(configuration));

        Assert.Contains($"Seed:Clients:web:{missing}", exception.Message, StringComparison.Ordinal);
    }

    private static IConfiguration Build(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();
}
