using IdentityServerProject.Pages.Admin.Clients;
using IdentityServerProject.Services.Clients;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class TokenSettingsPageTests
{
    [Fact]
    public async Task Should_RejectBothHandlersBeforeAccessingStore_When_MissingId()
    {
        var service = new Mock<IClientTokenSettingsService>(MockBehavior.Strict);
        var page = new TokenSettingsModel(service.Object);
        Assert.IsType<NotFoundResult>(await page.OnGetAsync(default));
        Assert.IsType<NotFoundResult>(await page.OnPostAsync(default));
        service.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_InvalidFormWithClientRemovedBeforeReload()
    {
        var service = new Mock<IClientTokenSettingsService>();
        var page = new TokenSettingsModel(service.Object) { Id = "missing" };
        page.ModelState.AddModelError("Input.RefreshTokenUsage", "Invalid usage");
        Assert.IsType<NotFoundResult>(await page.OnPostAsync(default));
        service.Verify(s => s.GetClientTokenSettingsAsync(ClientId.Create("missing"), default), Times.Once);
    }

    [Fact]
    public async Task Should_NotSwitchAwayFromLifetimeError_When_ValidConsentFields()
    {
        var service = new Mock<IClientTokenSettingsService>();
        service.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("client"), default))
            .ReturnsAsync(new ClientTokenSettingsModel { ClientId = ClientId.Create("client"), ClientName = "Client" });
        var page = new TokenSettingsModel(service.Object) { Id = "client" };
        page.ModelState.SetModelValue("Input.AllowOfflineAccess", "true", "true");
        page.ModelState.AddModelError("Input.AccessTokenLifetime", "Invalid lifetime");
        Assert.IsType<PageResult>(await page.OnPostAsync(default));
        Assert.Equal(0, page.ActiveTabIndex);
    }
}
