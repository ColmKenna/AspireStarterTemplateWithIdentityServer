using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsBasicsIntegrationTests(AdminPageFactory<IClientOverviewService> fixture) : IClassFixture<AdminPageFactory<IClientOverviewService>>
{
    private HttpClient CreateClient(IClientOverviewService clientDetailsService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(clientDetailsService, allowAutoRedirect);

    private static ClientBasicsModel SampleClientBasics(string id = "coop.market.razor") => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "Co-op Market Razor Client",
        Description = "Original Description"
    };

    private static IClientOverviewService MockService(ClientBasicsModel? basics = null, bool updateSuccess = true)
    {
        var mock = new Mock<IClientOverviewService>();
        mock.Setup(s => s.GetClientBasicsAsync(It.IsAny<ClientId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, CancellationToken _) =>
                id.Value == "non-existent" ? null : basics ?? SampleClientBasics(id.Value));
        mock.Setup(s => s.UpdateClientBasicsAsync(It.IsAny<ClientId>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(updateSuccess
                ? AdminMutationResult.Success()
                : AdminMutationResult.ValidationFailure("Input.ClientName", "Update failed."));
        return mock.Object;
    }

    [Fact]
    public async Task Should_Return200OKWithFormAndDisabledClientId_When_GetWithExistingClient()
    {
        ClientBasicsModel basics = SampleClientBasics("test-client");
        IClientOverviewService service = MockService(basics);
        using HttpClient httpClient = CreateClient(service);

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Basics/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        var clientNameInput = document.QuerySelector("input[name='Input.ClientName']") as IHtmlInputElement;
        Assert.NotNull(clientNameInput);
        Assert.Equal("Co-op Market Razor Client", clientNameInput!.Value);

        var descriptionArea = document.QuerySelector("textarea[name='Input.Description']") as IHtmlTextAreaElement;
        Assert.NotNull(descriptionArea);
        Assert.Equal("Original Description", descriptionArea!.Value);

        var clientIdInput = document.QuerySelector("input[disabled]") as IHtmlInputElement;
        Assert.NotNull(clientIdInput);
        Assert.Equal("test-client", clientIdInput!.Value);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_GetWithNonExistentClient()
    {
        IClientOverviewService service = MockService();
        using HttpClient httpClient = CreateClient(service);

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Basics/non-existent");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_RedirectToDetails_When_PostWithValidUpdates()
    {
        var mock = new Mock<IClientOverviewService>();
        mock.Setup(s => s.GetClientBasicsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleClientBasics("test-client"));
        mock.Setup(s => s.UpdateClientBasicsAsync(ClientId.Create("test-client"), "Updated Name", "Updated Desc",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Basics/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.ClientName", "Updated Name" },
            { "Input.Description", "Updated Desc" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Basics/test-client")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Clients/Details/test-client", response.Headers.Location?.OriginalString);

        mock.Verify(
            s => s.UpdateClientBasicsAsync(ClientId.Create("test-client"), "Updated Name", "Updated Desc",
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnFormWithValidationError_When_PostInvalidData()
    {
        ClientBasicsModel basics = SampleClientBasics("test-client");
        IClientOverviewService service = MockService(basics);
        using HttpClient httpClient = CreateClient(service, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Basics/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.ClientName", "" },
            { "Input.Description", "Updated Desc" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Basics/test-client")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? summary = document.QuerySelector(".validation-summary.validation-summary-errors");
        Assert.NotNull(summary);
        Assert.Equal("Client Name is required", document.QuerySelector("#client-name-error")!.TextContent);
        Mock.Get(service).Verify(s => s.UpdateClientBasicsAsync(It.IsAny<ClientId>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}