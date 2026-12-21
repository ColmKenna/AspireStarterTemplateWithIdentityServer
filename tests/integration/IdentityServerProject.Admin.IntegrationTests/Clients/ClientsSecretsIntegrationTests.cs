using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsSecretsIntegrationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>, IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClient(IClientSecretsService clientDetailsService, bool allowAutoRedirect = true)
    {
        var baseFactory = fixture;

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(clientDetailsService); });
        });
        _disposables.Add(factory);

        return factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = allowAutoRedirect
        });
    }

    private static ClientSecretsModel SampleSecrets(string id = "test-client", bool requireClientSecret = true,
        int secretCount = 2) => new()
    {
        ClientId = ClientId.Create(id),
        ClientName = "Co-op Market Razor Client",
        RequireClientSecret = requireClientSecret,
        Secrets = Enumerable.Range(1, secretCount)
            .Select(i => new ClientSecretSummary
                { Id = i, Description = $"Secret {i}", Created = DateTime.UtcNow.AddDays(-i) })
            .ToList()
    };

    private static IClientSecretsService MockService(
        ClientSecretsModel? details = null,
        ClientSecretGenerateResult? generateResult = null,
        ClientSecretRevokeResult? revokeResult = null)
    {
        var mock = new Mock<IClientSecretsService>();
        mock.Setup(s => s.GetClientSecretsAsync(It.IsAny<ClientId>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, CancellationToken _) =>
                id.Value == "non-existent" ? null : details ?? SampleSecrets(id.Value));
        mock.Setup(s => s.GenerateClientSecretAsync(It.IsAny<ClientId>(), It.IsAny<string>(), It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, string? _, DateTime? _, CancellationToken _) => id.Value == "non-existent"
                ? ClientSecretGenerateResult.Failed("Client not found.")
                : generateResult ?? ClientSecretGenerateResult.Succeeded("plaintext-secret-value"));
        mock.Setup(s => s.RevokeClientSecretAsync(It.IsAny<ClientId>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ClientId id, int _, CancellationToken _) => id.Value == "non-existent"
                ? ClientSecretRevokeResult.Failed("Client not found.")
                : revokeResult ?? ClientSecretRevokeResult.Succeeded());
        return mock.Object;
    }

    [Fact]
    public async Task Should_Return200OKWithSecretsListedAndNoRevealBanner_When_GetWithExistingClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Secrets/test-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.Null(document.QuerySelector("#secret-reveal-banner"));
        Assert.Equal(2, document.QuerySelectorAll("[data-action='revoke-secret']").Length);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_GetWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Secrets/non-existent");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_RenderDisabledRevokeButton_When_GetWithLastSecretOnConfidentialClient()
    {
        ClientSecretsModel details = SampleSecrets(requireClientSecret: true, secretCount: 1);
        using HttpClient httpClient = CreateClient(MockService(details));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Secrets/test-client");
        IDocument document = await GetDocumentAsync(response);

        var revokeButton = document.QuerySelector("[data-action='revoke-secret']") as IHtmlButtonElement;
        Assert.NotNull(revokeButton);
        Assert.True(revokeButton!.IsDisabled);
    }

    [Fact]
    public async Task Should_RenderEnabledRevokeButton_When_GetWithNotLastSecret()
    {
        ClientSecretsModel details = SampleSecrets(requireClientSecret: true, secretCount: 2);
        using HttpClient httpClient = CreateClient(MockService(details));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Secrets/test-client");
        IDocument document = await GetDocumentAsync(response);

        var revokeButtons = document.QuerySelectorAll("[data-action='revoke-secret']").OfType<IHtmlButtonElement>()
            .ToList();
        Assert.Equal(2, revokeButtons.Count);
        Assert.All(revokeButtons, b => Assert.False(b.IsDisabled));
    }

    [Fact]
    public async Task Should_RenderEnabledRevokeButton_When_GetWithLastSecretOnPublicClient()
    {
        ClientSecretsModel details = SampleSecrets(requireClientSecret: false, secretCount: 1);
        using HttpClient httpClient = CreateClient(MockService(details));

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Clients/Secrets/test-client");
        IDocument document = await GetDocumentAsync(response);

        var revokeButton = document.QuerySelector("[data-action='revoke-secret']") as IHtmlButtonElement;
        Assert.NotNull(revokeButton);
        Assert.False(revokeButton!.IsDisabled);
    }

    [Fact]
    public async Task Should_ShowRevealBannerOnce_When_PostGenerateThenGet()
    {
        var mock = new Mock<IClientSecretsService>();
        mock.Setup(s => s.GetClientSecretsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSecrets());
        mock.Setup(s => s.GenerateClientSecretAsync(ClientId.Create("test-client"), It.IsAny<string>(),
                It.IsAny<DateTime?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientSecretGenerateResult.Succeeded("brand-new-plaintext-secret"));

        var baseFactory = fixture;
        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => services.AddSingleton(mock.Object));
        });
        _disposables.Add(factory);
        using HttpClient httpClient = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true
        });

        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("Rotated secret"), "Description");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/test-client?handler=Generate")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage generateResponse = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, generateResponse.StatusCode); // auto-redirect followed

        IDocument afterGenerateDocument = await GetDocumentAsync(generateResponse);
        var revealInput = afterGenerateDocument.QuerySelector("#generated-secret-input") as IHtmlInputElement;
        Assert.NotNull(revealInput);
        Assert.Equal("brand-new-plaintext-secret", revealInput!.Value);

        // Subsequent GET must not repeat the reveal banner (TempData is consumed).
        using HttpResponseMessage secondGet = await httpClient.GetAsync("/Admin/Clients/Secrets/test-client");
        IDocument secondDocument = await GetDocumentAsync(secondGet);
        Assert.Null(secondDocument.QuerySelector("#secret-reveal-banner"));
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_PostGenerateWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/non-existent?handler=Generate")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_ReturnSamePageWithFieldErrorAndNotGenerate_When_PostGenerateWithOverlongDescription()
    {
        var mock = new Mock<IClientSecretsService>();
        mock.Setup(s => s.GetClientSecretsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSecrets());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(
            new StringContent(new string('x', ValidationConstants.MaxClientSecretDescriptionLength + 1)),
            "Description");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/test-client?handler=Generate")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);
        IElement? error = document.QuerySelector("[data-valmsg-for='Description']");
        Assert.NotNull(error);
        Assert.Contains(ValidationConstants.MaxClientSecretDescriptionLength.ToString(), error!.TextContent);
        mock.Verify(
            s => s.GenerateClientSecretAsync(It.IsAny<ClientId>(), It.IsAny<string>(), It.IsAny<DateTime?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_RedirectAndRemoveSecret_When_PostRevokeWithAllowed()
    {
        var mock = new Mock<IClientSecretsService>();
        mock.Setup(s => s.GetClientSecretsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSecrets());
        mock.Setup(s => s.RevokeClientSecretAsync(ClientId.Create("test-client"), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientSecretRevokeResult.Succeeded());

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("1"), "secretId");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/test-client?handler=Revoke")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        mock.Verify(s => s.RevokeClientSecretAsync(ClientId.Create("test-client"), 1, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_RedirectWithErrorAndNotRemove_When_PostRevokeWithBlockedLastSecret()
    {
        string blockReason =
            "This is the last secret on a confidential client and cannot be revoked. Generate a replacement secret first, or disable the client's secret requirement.";
        var mock = new Mock<IClientSecretsService>();
        mock.Setup(s => s.GetClientSecretsAsync(ClientId.Create("test-client"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleSecrets(secretCount: 1));
        mock.Setup(s => s.RevokeClientSecretAsync(ClientId.Create("test-client"), 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ClientSecretRevokeResult.Failed(blockReason));

        using HttpClient httpClient = CreateClient(mock.Object);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("1"), "secretId");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/test-client?handler=Revoke")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // followed redirect back to same page

        IDocument document = await GetDocumentAsync(response);
        IElement? errorAlert = document.QuerySelector(".alert-error");
        Assert.NotNull(errorAlert);
        Assert.Contains("last secret", errorAlert!.TextContent, StringComparison.OrdinalIgnoreCase);

        mock.Verify(s => s.RevokeClientSecretAsync(ClientId.Create("test-client"), 1, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_PostRevokeWithNonExistentClient()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Secrets/test-client");

        var content = new MultipartFormDataContent();
        content.Add(new StringContent(token), "__RequestVerificationToken");
        content.Add(new StringContent("1"), "secretId");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Secrets/non-existent?handler=Revoke")
        {
            Content = content
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}