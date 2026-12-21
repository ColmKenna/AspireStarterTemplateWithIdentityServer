using IdentityServerProject.Pages.Admin.Clients;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.SecretReveals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class ClientSecretsPageModelTests
{
    private static ClientSecretsModel MakeClientSecrets() => new()
    {
        ClientId = ClientId.Create("client-1"),
        ClientName = "Client One",
        RequireClientSecret = true,
        Secrets = []
    };

    [Fact]
    public async Task OnPostGenerateAsync_InvalidModelState_ActivatesGenerateTab()
    {
        var secretsService = new Mock<IClientSecretsService>();
        secretsService.Setup(s => s.GetClientSecretsAsync(ClientId.Create("client-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeClientSecrets());
        var revealService = new Mock<ISecretRevealService>(MockBehavior.Strict);

        var model = new SecretsModel(secretsService.Object, revealService.Object) { Id = "client-1" };
        model.ModelState.AddModelError("Description", "Description is too long.");

        IActionResult result = await model.OnPostGenerateAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal(1, model.ActiveTabIndex);
        secretsService.Verify(
            s => s.GenerateClientSecretAsync(It.IsAny<ClientId>(), It.IsAny<string?>(), It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostGenerateAsync_ServiceValidationFailure_ActivatesGenerateTabAndAddsErrors()
    {
        var secretsService = new Mock<IClientSecretsService>();
        secretsService.Setup(s => s.GenerateClientSecretAsync(ClientId.Create("client-1"), It.IsAny<string?>(),
                It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientSecretGenerateResult.ValidationFailure(
                "Expiration", "Expiration date must be in the future."));
        secretsService.Setup(s => s.GetClientSecretsAsync(ClientId.Create("client-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeClientSecrets());
        var revealService = new Mock<ISecretRevealService>(MockBehavior.Strict);

        var model = new SecretsModel(secretsService.Object, revealService.Object)
        {
            Id = "client-1",
            Expiration = DateTime.UtcNow.AddDays(-1)
        };

        IActionResult result = await model.OnPostGenerateAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal(1, model.ActiveTabIndex);
        Assert.Equal("Expiration date must be in the future.",
            model.ModelState["Expiration"]!.Errors.Single().ErrorMessage);
    }
}
