using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsPermissionsIntegrationTests(AdminPageFactory<IClientPermissionsService> fixture) : IClassFixture<AdminPageFactory<IClientPermissionsService>>
{
    private HttpClient CreateClient(IClientPermissionsService clientDetailsService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(clientDetailsService, allowAutoRedirect);

    private static ClientPermissionsModel SampleInteractivePermissions(string id = "test-client") => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "Co-op Market Razor Client",
        IsInteractive = true,
        AllowedScopes = new List<string> { "openid", "profile", "coop.market.api" },
        AvailableIdentityScopes = new List<string> { "openid", "profile", "email" },
        AvailableApiScopes = new List<string> { "coop.market.api", "coop.market.admin" }
    };

    private static ClientPermissionsModel SampleM2MPermissions(string id = "test-m2m-client") => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "M2M Client",
        IsInteractive = false,
        AllowedScopes = new List<string> { "coop.market.api" },
        AvailableIdentityScopes = new List<string>(),
        AvailableApiScopes = new List<string> { "coop.market.api", "coop.market.admin" }
    };

    private static IClientPermissionsService MockService(ClientPermissionsModel? details = null, bool updateSuccess = true)
    {
        var mock = new Mock<IClientPermissionsService>();
        mock.Setup(s => s.GetClientPermissionsAsync(It.IsAny<ClientId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, CancellationToken _) =>
                id.Value == "non-existent" ? null : details ?? SampleInteractivePermissions(id.Value));
        mock.Setup(s =>
                s.UpdateClientPermissionsAsync(It.IsAny<ClientId>(), It.IsAny<ScopeSet>(),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, ScopeSet _, CancellationToken _) =>
                id.Value == "non-existent"
                    ? AdminMutationResult.NotFoundResult()
                    : updateSuccess
                        ? AdminMutationResult.Success()
                        : AdminMutationResult.ValidationFailure("Input.AllowedScopes", "Update failed."));
        return mock.Object;
    }

    [Fact]
    public async Task Should_RenderOpenIdCheckedAndDisabled_When_GetInteractiveClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleInteractivePermissions()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        IHtmlInputElement? openIdCheckbox = document.QuerySelectorAll("input[type='checkbox']")
            .OfType<IHtmlInputElement>()
            .FirstOrDefault(cb =>
                cb.NextElementSibling?.TextContent.Trim() == "openid" ||
                cb.ParentElement?.TextContent.Contains("openid") == true);
        Assert.NotNull(openIdCheckbox);
        Assert.True(openIdCheckbox!.IsChecked);
        Assert.True(openIdCheckbox.IsDisabled);

        // Disabled checkbox won't post, so a hidden input carries the enforced value.
        IElement? hiddenOpenId =
            document.QuerySelector("input[type='hidden'][name='Input.AllowedScopes'][value='openid']");
        Assert.NotNull(hiddenOpenId);

        var profileCheckbox =
            document.QuerySelector("input[name='Input.AllowedScopes'][value='profile']") as IHtmlInputElement;
        Assert.NotNull(profileCheckbox);
        Assert.True(profileCheckbox!.IsChecked);
    }

    [Fact]
    public async Task Should_NotRenderIdentityResourcesSection_When_GetWithM2MClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleM2MPermissions()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/test-m2m-client");
        IDocument document = await GetDocumentAsync(response);

        IEnumerable<string> panelHeadings =
            document.QuerySelectorAll("form h2.panel-title").Select(h => h.TextContent.Trim());
        Assert.DoesNotContain("Identity Resources", panelHeadings);
        Assert.Null(document.QuerySelector("input[name='Input.AllowedScopes'][value='openid']"));

        var apiScopeCheckbox =
            document.QuerySelector("input[name='Input.AllowedScopes'][value='coop.market.api']") as IHtmlInputElement;
        Assert.NotNull(apiScopeCheckbox);
        Assert.True(apiScopeCheckbox!.IsChecked);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_GetWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/non-existent");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_RedirectToDetailsAndPersists_When_PostWithAddingAndRemovingApiScopes()
    {
        var mock = new Mock<IClientPermissionsService>();
        mock.Setup(s => s.GetClientPermissionsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleInteractivePermissions());
        mock.Setup(s =>
                s.UpdateClientPermissionsAsync(ClientId.Create("test-client"), It.IsAny<ScopeSet>(),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Permissions/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("openid"), "Input.AllowedScopes");
        content.Add(new StringContent("coop.market.admin"), "Input.AllowedScopes");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Permissions/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Clients/Details/test-client", response.Headers.Location?.OriginalString);

        mock.Verify(s => s.UpdateClientPermissionsAsync(
            ClientId.Create("test-client"),
            It.Is<ScopeSet>(scopes =>
                scopes.Contains(ScopeName.Create("coop.market.admin")) &&
                !scopes.Contains(ScopeName.Create("coop.market.api"))),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_PostWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Permissions/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("openid"), "Input.AllowedScopes");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Permissions/non-existent")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_NameBothScopeGroups_When_GetInteractiveClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleInteractivePermissions()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/test-client");
        IDocument document = await GetDocumentAsync(response);

        // Both collections are grouped, so a screen reader announces which set a
        // checkbox belongs to. The legends are hidden because the tab labels already
        // show the same names.
        string[] legends = document.QuerySelectorAll("fieldset.fieldset-plain > legend")
            .Select(legend => legend.TextContent.Trim())
            .ToArray();

        Assert.Equal(new[] { "Identity resources", "API scopes" }, legends);
        Assert.All(document.QuerySelectorAll("fieldset.fieldset-plain > legend"),
            legend => Assert.Contains("visually-hidden", legend.ClassName!));
    }

    [Fact]
    public async Task Should_KeepSubmittedScopeNamesAndTheOpenIdHiddenValue_When_GetInteractiveClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleInteractivePermissions()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/test-client");
        IDocument document = await GetDocumentAsync(response);

        Assert.All(document.QuerySelectorAll("fieldset.fieldset-plain input[type=checkbox][name]"),
            input => Assert.Equal("Input.AllowedScopes", input.GetAttribute("name")));

        var hidden = document.QuerySelector("input[type=hidden][name='Input.AllowedScopes']") as IHtmlInputElement;
        Assert.NotNull(hidden);
        Assert.Equal("openid", hidden!.Value);
    }

    [Fact]
    public async Task Should_NameItsOnlyScopeGroup_When_GetWithMachineClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleM2MPermissions()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Permissions/test-m2m-client");
        IDocument document = await GetDocumentAsync(response);

        string[] legends = document.QuerySelectorAll("fieldset.fieldset-plain > legend")
            .Select(legend => legend.TextContent.Trim())
            .ToArray();

        Assert.Equal(new[] { "API scopes" }, legends);
    }
}
