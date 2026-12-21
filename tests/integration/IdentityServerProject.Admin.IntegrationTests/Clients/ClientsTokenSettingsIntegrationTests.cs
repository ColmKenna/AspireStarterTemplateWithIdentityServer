using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using Duende.IdentityServer.Models;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsTokenSettingsIntegrationTests(AdminPageFactory<IClientTokenSettingsService> fixture) : IClassFixture<AdminPageFactory<IClientTokenSettingsService>>
{
    private HttpClient CreateClient(IClientTokenSettingsService clientDetailsService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(clientDetailsService, allowAutoRedirect);

    private static ClientTokenSettingsModel SampleSettings(string id = "test-client") => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "Co-op Market Razor Client",
        AccessTokenLifetime = TokenLifetime.FromSeconds(3600),
        IdentityTokenLifetime = TokenLifetime.FromSeconds(300),
        RequireConsent = false,
        AllowOfflineAccess = true
    };

    private static IClientTokenSettingsService MockService(ClientTokenSettingsModel? details = null,
        bool updateSuccess = true)
    {
        var mock = new Mock<IClientTokenSettingsService>();
        mock.Setup(s => s.GetClientTokenSettingsAsync(It.IsAny<ClientId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, CancellationToken _) =>
                id.Value == "non-existent" ? null : details ?? SampleSettings(id.Value));
        mock.Setup(s => s.UpdateClientTokenSettingsAsync(It.IsAny<ClientId>(),
                It.IsAny<ClientTokenSettingsInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, ClientTokenSettingsInputModel _, CancellationToken _) =>
                id.Value == "non-existent"
                    ? AdminMutationResult.NotFoundResult()
                    : updateSuccess
                        ? AdminMutationResult.Success()
                        : AdminMutationResult.ValidationFailure("Input", "Update failed."));
        return mock.Object;
    }

    [Fact]
    public async Task Should_Return200WithForm_When_GetWithExistingClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/TokenSettings/test-client");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? heading = document.QuerySelector("h1, h2");
        Assert.NotNull(heading);
        Assert.Contains("Token Settings", heading!.TextContent);
    }

    [Fact]
    public async Task Should_PopulateCurrentValues_When_GetWithExistingClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/TokenSettings/test-client");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        string? accessLifetime =
            document.QuerySelector("input[name='Input.AccessTokenLifetime']")?.GetAttribute("value");
        string? identityLifetime =
            document.QuerySelector("input[name='Input.IdentityTokenLifetime']")?.GetAttribute("value");

        Assert.Equal("3600", accessLifetime);
        Assert.Equal("300", identityLifetime);
    }

    [Fact]
    public async Task Should_RenderValidationConstantsRangeHintsAndAriaDescribedByOrder_When_Get()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/TokenSettings/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        IElement? accessInput = document.QuerySelector("input[name='Input.AccessTokenLifetime']");
        IElement? accessHint = document.QuerySelector("small#access-token-lifetime-help.form-text");
        Assert.NotNull(accessInput);
        Assert.NotNull(accessHint);
        Assert.Equal(ValidationConstants.MinAccessTokenLifetime.ToString(), accessInput!.GetAttribute("min"));
        Assert.Equal(ValidationConstants.MaxAccessTokenLifetime.ToString(), accessInput.GetAttribute("max"));
        Assert.Equal("access-token-lifetime-help access-token-lifetime-error", accessInput.GetAttribute("aria-describedby"));
        Assert.Equal("Between 60 and 86400 seconds (1 minute to 24 hours).", accessHint!.TextContent.Trim());

        IElement? identityInput = document.QuerySelector("input[name='Input.IdentityTokenLifetime']");
        IElement? identityHint = document.QuerySelector("small#identity-token-lifetime-help.form-text");
        Assert.NotNull(identityInput);
        Assert.NotNull(identityHint);
        Assert.Equal(ValidationConstants.MinIdentityTokenLifetime.ToString(), identityInput!.GetAttribute("min"));
        Assert.Equal(ValidationConstants.MaxIdentityTokenLifetime.ToString(), identityInput.GetAttribute("max"));
        Assert.Equal("identity-token-lifetime-help identity-token-lifetime-error", identityInput.GetAttribute("aria-describedby"));
        Assert.Equal("Between 60 and 3600 seconds (1 minute to 1 hour).", identityHint!.TextContent.Trim());

        IElement? absoluteInput = document.QuerySelector("input[name='Input.AbsoluteRefreshTokenLifetime']");
        IElement? absoluteHint = document.QuerySelector("small#absolute-refresh-token-lifetime-help.form-text");
        Assert.NotNull(absoluteInput);
        Assert.NotNull(absoluteHint);
        Assert.Equal(ValidationConstants.MinRefreshTokenLifetime.ToString(), absoluteInput!.GetAttribute("min"));
        Assert.Equal(ValidationConstants.MaxAbsoluteRefreshTokenLifetime.ToString(), absoluteInput.GetAttribute("max"));
        Assert.Equal("absolute-refresh-token-lifetime-help absolute-refresh-token-lifetime-error", absoluteInput.GetAttribute("aria-describedby"));
        Assert.Equal("Between 60 and 31536000 seconds (1 minute to 365 days).", absoluteHint!.TextContent.Trim());

        IElement? slidingInput = document.QuerySelector("input[name='Input.SlidingRefreshTokenLifetime']");
        IElement? slidingHint = document.QuerySelector("small#sliding-refresh-token-lifetime-help.form-text");
        Assert.NotNull(slidingInput);
        Assert.NotNull(slidingHint);
        Assert.Equal(ValidationConstants.MinRefreshTokenLifetime.ToString(), slidingInput!.GetAttribute("min"));
        Assert.Equal(ValidationConstants.MaxSlidingRefreshTokenLifetime.ToString(), slidingInput.GetAttribute("max"));
        Assert.Equal("sliding-refresh-token-lifetime-help sliding-refresh-token-lifetime-error", slidingInput.GetAttribute("aria-describedby"));
        Assert.Equal(
            "Between 60 and 15552000 seconds (1 minute to 180 days). Cannot exceed the absolute refresh token lifetime.",
            slidingHint!.TextContent.Trim());
    }

    [Fact]
    public async Task Should_Return404_When_GetWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/TokenSettings/non-existent");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_RedirectToDetails_When_PostWithValidInput()
    {
        var mock = new Mock<IClientTokenSettingsService>();
        mock.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSettings());
        mock.Setup(s => s.UpdateClientTokenSettingsAsync(ClientId.Create("test-client"),
                It.IsAny<ClientTokenSettingsInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/TokenSettings/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.AccessTokenLifetime", "7200" },
            { "Input.IdentityTokenLifetime", "600" },
            { "Input.RequireConsent", "true" },
            { "Input.AllowOfflineAccess", "true" },
            { "Input.RefreshTokenUsage", "1" },
            { "Input.RefreshTokenExpiration", "1" },
            { "Input.AbsoluteRefreshTokenLifetime", "172800" },
            { "Input.SlidingRefreshTokenLifetime", "72000" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/TokenSettings/test-client")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Clients/Details/test-client", response.Headers.Location?.OriginalString);

        mock.Verify(s => s.UpdateClientTokenSettingsAsync(
            ClientId.Create("test-client"),
            It.Is<ClientTokenSettingsInputModel>(m => m.AccessTokenLifetime == 7200
                                                      && m.IdentityTokenLifetime == 600
                                                      && m.RequireConsent
                                                      && m.AllowOfflineAccess
                                                      && m.RefreshToken != null
                                                      && m.RefreshToken.Usage == TokenUsage.OneTimeOnly
                                                      && m.RefreshToken.Expiration == TokenExpiration.Absolute
                                                      && m.RefreshToken.AbsoluteLifetime == 172800
                                                      && m.RefreshToken.SlidingLifetime == 72000),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("100000", "300", "#access-token-lifetime-error", "Access Token Lifetime must be between 60 and 86400 seconds (1 minute to 24 hours).")]
    [InlineData("3600", "5000", "#identity-token-lifetime-error", "Identity Token Lifetime must be between 60 and 3600 seconds (1 minute to 1 hour).")]
    public async Task Should_ShowFieldErrorWithoutSaving_When_PostTokenLifetimeOutOfRange(string access, string identity,
        string selector, string message)
    {
        var mock = new Mock<IClientTokenSettingsService>();
        mock.Setup(s => s.GetClientTokenSettingsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSettings());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/TokenSettings/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.AccessTokenLifetime", access },
            { "Input.IdentityTokenLifetime", identity }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/TokenSettings/test-client")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.NotNull(document.QuerySelector(".validation-summary.validation-summary-errors"));
        Assert.Equal(message, document.QuerySelector(selector)!.TextContent);
        mock.Verify(
            s => s.UpdateClientTokenSettingsAsync(It.IsAny<ClientId>(), It.IsAny<ClientTokenSettingsInputModel>(),
                It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_ReturnValidationErrorWithLifetimesTabActive_When_PostWithIdentityTokenLifetimeOutOfRange()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/TokenSettings/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.AccessTokenLifetime", "3600" },
            { "Input.IdentityTokenLifetime", "5000" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/TokenSettings/test-client")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? activeTab = document.QuerySelector("#client-token-settings-tabs > ck-tab[active]");
        Assert.NotNull(activeTab);
        Assert.Equal("Token Lifetimes", activeTab!.GetAttribute("label"));
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_PostWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/TokenSettings/test-client");

        var formValues = new Dictionary<string, string>
        {
            { "__RequestVerificationToken", token },
            { "Input.AccessTokenLifetime", "3600" },
            { "Input.IdentityTokenLifetime", "300" }
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/TokenSettings/non-existent")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("AbsoluteRefreshTokenLifetime", "60", true)]
    [InlineData("SlidingRefreshTokenLifetime", "60", true)]
    [InlineData("SlidingRefreshTokenLifetime", "invalid", false)]
    public async Task Should_SelectConsentTab_When_PostWithRefreshTokenError(string field, string value, bool reachesService)
    {
        var service = MockService();
        var mock = Mock.Get(service);
        mock.Setup(s => s.UpdateClientTokenSettingsAsync(It.IsAny<ClientId>(),
                It.IsAny<ClientTokenSettingsInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure($"Input.{field}", "Invalid refresh lifetime"));
        using var client = CreateClient(service, false);
        const string url = "/Admin/Clients/TokenSettings/test-client";
        var (token, cookie) = await ExtractAntiForgeryTokenAndCookieAsync(client, url);
        using var request = CreatePostWithAntiforgery(url, cookie, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.AccessTokenLifetime"] = "3600",
            ["Input.IdentityTokenLifetime"] = "300",
            ["Input.AllowOfflineAccess"] = "true",
            [$"Input.{field}"] = value
        }));
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await GetDocumentAsync(response);
        var active = Assert.Single(document.QuerySelectorAll("#client-token-settings-tabs > ck-tab[active]"));
        Assert.Equal("Consent & Offline Access", active.GetAttribute("label"));
        Assert.NotEmpty(active.QuerySelector($"[data-valmsg-for='Input.{field}']")!.TextContent);
        mock.Verify(s => s.UpdateClientTokenSettingsAsync(It.IsAny<ClientId>(),
            It.IsAny<ClientTokenSettingsInputModel>(), It.IsAny<CancellationToken>()),
            reachesService ? Times.Once() : Times.Never());
    }
}
