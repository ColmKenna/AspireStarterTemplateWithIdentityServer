using IdentityServerProject.Pages.Admin.Clients;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.SecretReveals;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Clients;

public class ClientsCreatePageModelTests
{
    private static CreateModel CreatePage()
    {
        var service = new Mock<IClientCreateService>(MockBehavior.Strict);
        service.Setup(s => s.GetAvailableScopesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(["openid"]);
        return new CreateModel(service.Object, new ClientPresetService(), Mock.Of<ISecretRevealService>());
    }

    [Fact]
    public async Task Should_InitializePresetDefaultsAndAvailableScopes_When_OnGet()
    {
        var pageModel = CreatePage();

        await pageModel.OnGetAsync(null, CancellationToken.None);

        Assert.Equal("web", pageModel.Input.SelectedPreset);
        Assert.True(pageModel.Input.RequirePkce);
        Assert.True(pageModel.Input.RequireClientSecret);
        Assert.NotEmpty(pageModel.AvailableScopes);
    }

    [Fact]
    public async Task Should_ReturnPageWithModelError_When_OnPostWithInvalidModelState()
    {
        var pageModel = CreatePage();
        pageModel.ModelState.AddModelError("Input.ClientId", "Required");

        IActionResult result = await pageModel.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(pageModel.ModelState.IsValid);
        Assert.Contains(pageModel.AvailablePresets, p => p.Id == "web");
        Assert.Equal(["openid"], pageModel.AvailableScopes);
    }

    [Fact]
    public async Task Should_SetTempDataAndRedirectToPage_When_OnPostSucceeds()
    {
        var mockService = new Mock<IClientCreateService>();
        mockService
            .Setup(s => s.CreateClientAsync(It.IsAny<ClientCreateInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientCreateResult.Succeeded("new-web-client", "secret123"));

        var httpContext = new DefaultHttpContext();
        var tempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());

        var presets = new ClientPresetService();
        var revealService = new Mock<ISecretRevealService>();
        revealService.Setup(service => service.IssueAsync(
                new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "new-web-client"),
                "secret123",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretRevealTicket(SecretRevealHandle.Create("opaque-handle"),
                DateTimeOffset.UtcNow.AddMinutes(5)));

        var pageModel = new CreateModel(mockService.Object, presets, revealService.Object)
        {
            TempData = tempData,
            Input = new ClientCreateInputModel
            {
                ClientId = "new-web-client",
                ClientName = "New Web Client",
                SelectedPreset = "web"
            }
        };

        IActionResult result = await pageModel.OnPostAsync(CancellationToken.None);

        RedirectToPageResult redirectResult = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Create", redirectResult.PageName);
        Assert.Equal("new-web-client", redirectResult.RouteValues!["clientId"]);
        Assert.False(redirectResult.RouteValues.ContainsKey("token"));
        Assert.Equal("opaque-handle", pageModel.SecretRevealHandle);
        Assert.DoesNotContain("secret123", pageModel.TempData.Values.OfType<string>());
    }
}