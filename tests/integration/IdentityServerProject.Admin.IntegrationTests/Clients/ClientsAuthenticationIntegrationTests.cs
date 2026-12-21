using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsAuthenticationIntegrationTests(AdminPageFactory<IClientAuthenticationService> fixture) : IClassFixture<AdminPageFactory<IClientAuthenticationService>>
{
    private HttpClient CreateClient(IClientAuthenticationService clientDetailsService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(clientDetailsService, allowAutoRedirect);

    private static ClientAuthenticationModel SampleAuthentication(string id = "test-client") => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "Co-op Market Razor Client",
        RequirePkce = true,
        RequireClientSecret = true,
        GrantTypes = new List<string> { "authorization_code" },
        RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
        AllowedCorsOrigins = new List<string> { "https://localhost:5001" },
        HasDrifted = false,
        DriftDetails = null
    };

    private static IClientAuthenticationService MockService(ClientAuthenticationModel? details = null,
        bool updateSuccess = true)
    {
        var mock = new Mock<IClientAuthenticationService>();
        mock.Setup(s => s.GetClientAuthenticationAsync(It.IsAny<ClientId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, CancellationToken _) =>
                id.Value == "non-existent" ? null : details ?? SampleAuthentication(id.Value));
        mock.Setup(s => s.UpdateClientAuthenticationAsync(It.IsAny<ClientId>(),
                It.IsAny<ClientAuthenticationInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, ClientAuthenticationInputModel _, CancellationToken _) =>
                id.Value == "non-existent"
                    ? AdminMutationResult.NotFoundResult()
                    : updateSuccess
                        ? AdminMutationResult.Success()
                        : AdminMutationResult.ValidationFailure("Input", "Error"));
        return mock.Object;
    }

    [Fact]
    public async Task Should_Return200OKWithCurrentConfiguration_When_GetWithExistingClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        var pkceCheckbox = document.QuerySelector("input[name='Input.RequirePkce']") as IHtmlInputElement;
        Assert.NotNull(pkceCheckbox);
        Assert.True(pkceCheckbox!.IsChecked);

        var authCodeCheckbox =
            document.QuerySelector("input[name='Input.GrantTypes'][value='authorization_code']") as IHtmlInputElement;
        Assert.NotNull(authCodeCheckbox);
        Assert.True(authCodeCheckbox!.IsChecked);

        var redirectUriInput = document.QuerySelector("input[name='Input.RedirectUris']") as IHtmlInputElement;
        Assert.NotNull(redirectUriInput);
        Assert.Equal("https://localhost:5001/signin-oidc", redirectUriInput!.Value);

        var corsOriginInput = document.QuerySelector("input[name='Input.CorsOrigins']") as IHtmlInputElement;
        Assert.NotNull(corsOriginInput);
        Assert.Equal("https://localhost:5001", corsOriginInput!.Value);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_GetWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/non-existent");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_RenderDriftBadge_When_GetWithDriftedClient()
    {
        ClientAuthenticationModel details = SampleAuthentication();
        details.HasDrifted = true;
        details.DriftDetails = "Client secret is not required, preset 'web' expects required";
        using HttpClient httpClient = CreateClient(MockService(details));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/test-client");
        IDocument document = await GetDocumentAsync(response);

        IElement? badge = document.QuerySelector(".drift-badge");
        Assert.NotNull(badge);
        Assert.Contains("Drifted from preset", badge!.TextContent);
    }

    [Fact]
    public async Task Should_NotRenderDriftBadge_When_GetWithNonDriftedClient()
    {
        using HttpClient httpClient = CreateClient(MockService(SampleAuthentication()));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/test-client");
        IDocument document = await GetDocumentAsync(response);

        Assert.Null(document.QuerySelector(".drift-badge"));
    }

    [Fact]
    public async Task Should_RedirectToDetailsAndPersists_When_PostWithAddingRedirectUri()
    {
        var mock = new Mock<IClientAuthenticationService>();
        mock.Setup(s => s.GetClientAuthenticationAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleAuthentication());
        mock.Setup(s => s.UpdateClientAuthenticationAsync(ClientId.Create("test-client"),
                It.IsAny<ClientAuthenticationInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("true"), "Input.RequirePkce");
        content.Add(new StringContent("true"), "Input.RequireClientSecret");
        content.Add(new StringContent("authorization_code"), "Input.GrantTypes");
        content.Add(new StringContent("https://localhost:5001/signin-oidc"), "Input.RedirectUris");
        content.Add(new StringContent("https://newapp.example.com/callback"), "Input.RedirectUris");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Clients/Details/test-client", response.Headers.Location?.OriginalString);

        mock.Verify(s => s.UpdateClientAuthenticationAsync(
            ClientId.Create("test-client"),
            It.Is<ClientAuthenticationInputModel>(m =>
                m.RedirectUris.Contains("https://newapp.example.com/callback") &&
                m.RedirectUris.Contains("https://localhost:5001/signin-oidc")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_PersistRemoval_When_PostWithRemovingRedirectUri()
    {
        var mock = new Mock<IClientAuthenticationService>();
        mock.Setup(s => s.GetClientAuthenticationAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleAuthentication());
        mock.Setup(s => s.UpdateClientAuthenticationAsync(ClientId.Create("test-client"),
                It.IsAny<ClientAuthenticationInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        // Simulate the redirect URI row being removed client-side: submit without it.
        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("true"), "Input.RequirePkce");
        content.Add(new StringContent("true"), "Input.RequireClientSecret");
        content.Add(new StringContent("authorization_code"), "Input.GrantTypes");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        mock.Verify(s => s.UpdateClientAuthenticationAsync(
            ClientId.Create("test-client"),
            It.Is<ClientAuthenticationInputModel>(m => m.RedirectUris.Count == 0),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_PersistNewSelection_When_PostWithChangingGrantTypes()
    {
        var mock = new Mock<IClientAuthenticationService>();
        mock.Setup(s => s.GetClientAuthenticationAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleAuthentication());
        mock.Setup(s => s.UpdateClientAuthenticationAsync(ClientId.Create("test-client"),
                It.IsAny<ClientAuthenticationInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("false"), "Input.RequirePkce");
        content.Add(new StringContent("true"), "Input.RequireClientSecret");
        content.Add(new StringContent("client_credentials"), "Input.GrantTypes");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        mock.Verify(s => s.UpdateClientAuthenticationAsync(
            ClientId.Create("test-client"),
            It.Is<ClientAuthenticationInputModel>(m => m.GrantTypes.Single() == "client_credentials" && !m.RequirePkce),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnValidationError_When_PostWithNoGrantTypesSelected()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("true"), "Input.RequirePkce");
        content.Add(new StringContent("true"), "Input.RequireClientSecret");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? summary = document.QuerySelector(".validation-summary");
        Assert.NotNull(summary);
        Assert.Contains("grant type", summary!.TextContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_ReturnValidationErrorWithUrisTabActive_When_PostWithMalformedRedirectUri()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("authorization_code"), "Input.GrantTypes");
        content.Add(new StringContent("not-a-url"), "Input.RedirectUris");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? activeTab = document.QuerySelector("#client-authentication-tabs > ck-tab[active]");
        Assert.NotNull(activeTab);
        Assert.Equal("Redirect & CORS URIs", activeTab!.GetAttribute("label"));
        Assert.Contains("absolute HTTP or HTTPS URL", document.QuerySelector(".validation-summary")!.TextContent);
    }

    [Fact]
    public async Task Should_ReturnFieldErrorsAndNotCallMutationService_When_PostWithOverlongAuthenticationValues()
    {
        var mock = new Mock<IClientAuthenticationService>();
        mock.Setup(s => s.GetClientAuthenticationAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleAuthentication());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent(new string('g', ValidationConstants.MaxGrantTypeLength + 1)), "Input.GrantTypes");
        content.Add(
            new StringContent("https://example.com/" + new string('r', ValidationConstants.MaxClientRedirectUriLength)),
            "Input.RedirectUris");
        content.Add(
            new StringContent("https://example.com/" +
                              new string('p', ValidationConstants.MaxClientPostLogoutRedirectUriLength)),
            "Input.PostLogoutRedirectUris");
        content.Add(
            new StringContent("https://example.com/" + new string('c', ValidationConstants.MaxClientCorsOriginLength)),
            "Input.CorsOrigins");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/test-client")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? summary = document.QuerySelector(".validation-summary");
        Assert.NotNull(summary);
        Assert.Contains("Grant types cannot exceed", summary!.TextContent);
        Assert.Contains("absolute HTTP or HTTPS URL", summary.TextContent);
        IElement? activeTab = document.QuerySelector("#client-authentication-tabs > ck-tab[active]");
        Assert.Equal("Redirect & CORS URIs", activeTab?.GetAttribute("label"));
        mock.Verify(
            service => service.UpdateClientAuthenticationAsync(
                It.IsAny<ClientId>(), It.IsAny<ClientAuthenticationInputModel>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_PostWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Authentication/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("authorization_code"), "Input.GrantTypes");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Authentication/non-existent")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_DescribeTheGrantTypeGroupRequirementWithoutRequiringEveryOption_When_Get()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/test-client");
        IDocument document = await GetDocumentAsync(response);

        IElement? fieldset = document.QuerySelector("fieldset[aria-describedby='grant-types-requirement']");
        Assert.NotNull(fieldset);

        IElement? requirement = document.GetElementById("grant-types-requirement");
        Assert.NotNull(requirement);
        Assert.Contains("at least one", requirement!.TextContent, StringComparison.OrdinalIgnoreCase);

        // The rule is "any one of these", so no single checkbox may carry required:
        // that would demand every option instead.
        IHtmlInputElement[] grantTypes = fieldset!.QuerySelectorAll("input[name='Input.GrantTypes']")
            .Cast<IHtmlInputElement>()
            .ToArray();

        Assert.NotEmpty(grantTypes);
        Assert.All(grantTypes, checkbox => Assert.False(checkbox.IsRequired));
    }

    [Fact]
    public async Task Should_RenderDriftWarningBannerWithRoleStatus_When_GetWithDriftedClient()
    {
        ClientAuthenticationModel drifted = SampleAuthentication();
        drifted.HasDrifted = true;
        drifted.DriftDetails = "Grant types differ from Web App preset.";
        using HttpClient httpClient = CreateClient(MockService(drifted));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Authentication/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? driftBanner = document.QuerySelector(".alert-warning-drift");
        Assert.NotNull(driftBanner);
        Assert.Equal("status", driftBanner!.GetAttribute("role"));
        Assert.Contains("Drifted from preset", driftBanner.TextContent);
    }
}
