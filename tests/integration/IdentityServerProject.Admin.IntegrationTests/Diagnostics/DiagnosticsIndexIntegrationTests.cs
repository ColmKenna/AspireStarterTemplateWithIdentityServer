using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Diagnostics;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Diagnostics;

public class DiagnosticsIndexIntegrationTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClient(IDiagnosticsService diagnosticsService)
    {
        var baseFactory = new AdminWebFactory();
        _disposables.Add(baseFactory);

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(diagnosticsService); });
        });
        _disposables.Add(factory);

        return factory.CreateClient();
    }

    private static IDiagnosticsService MockService(DiagnosticsModel model)
    {
        var mock = new Mock<IDiagnosticsService>();
        mock.Setup(s => s.GetDiagnosticsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(model);
        return mock.Object;
    }

    private static async Task<IDocument> GetDocumentAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return await context.OpenAsync(req => req.Content(content));
    }

    private static DiagnosticsModel AllHealthyModel() => new()
    {
        StoreHealth = new List<StoreHealthStatus>
        {
            new() { Name = "Identity Store", IsHealthy = true, Detail = "Connected" },
            new() { Name = "Configuration Store", IsHealthy = true, Detail = "Connected" },
            new() { Name = "Operational Store", IsHealthy = true, Detail = "Connected" }
        },
        SigningKeyId = "test-key-id-123",
        SigningAlgorithm = "RS256",
        ActiveValidationKeys = new List<SigningKeySummary>
        {
            new() { KeyId = "test-key-id-123", Algorithm = "RS256", IsX509Certificate = false }
        }
    };

    [Fact]
    public async Task Get_RendersHealthyBadgesForAllStores()
    {
        HttpClient httpClient = CreateClient(MockService(AllHealthyModel()));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IHtmlCollection<IElement> badges = document.QuerySelectorAll(".status-badge");
        Assert.Equal(3, badges.Length);
        Assert.All(badges, b => Assert.Equal("Healthy", b.TextContent.Trim()));
    }

    [Fact]
    public async Task Get_DegradedStore_RendersDegradedBadge()
    {
        DiagnosticsModel model = AllHealthyModel();
        model.StoreHealth[1] = new StoreHealthStatus
            { Name = "Configuration Store", IsHealthy = false, Detail = "Unable to connect to the store." };

        HttpClient httpClient = CreateClient(MockService(model));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        IElement? configCard = document.QuerySelector("#store-health-configuration-store");
        Assert.NotNull(configCard);
        IElement? badge = configCard!.QuerySelector(".status-badge");
        Assert.NotNull(badge);
        Assert.Equal("Degraded", badge!.TextContent.Trim());
        Assert.Contains("Unable to connect", configCard.TextContent);
    }

    [Fact]
    public async Task Get_RendersSigningKeyIdAndAlgorithm()
    {
        HttpClient httpClient = CreateClient(MockService(AllHealthyModel()));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        IElement? keyIdElement = document.QuerySelector("#active-signing-key-id");
        Assert.NotNull(keyIdElement);
        Assert.Equal("test-key-id-123", keyIdElement!.TextContent.Trim());
        Assert.Contains("RS256", document.Body!.TextContent);
    }

    [Fact]
    public async Task Get_RendersActiveValidationKeysList()
    {
        HttpClient httpClient = CreateClient(MockService(AllHealthyModel()));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        IElement? keysList = document.QuerySelector("#active-validation-keys");
        Assert.NotNull(keysList);
        Assert.Contains("test-key-id-123", keysList!.TextContent);
    }

    [Fact]
    public async Task Get_NoReservedClaims_RendersEmptyState()
    {
        HttpClient httpClient = CreateClient(MockService(AllHealthyModel()));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        Assert.NotNull(document.QuerySelector("#reserved-claims-empty"));
        Assert.Null(document.QuerySelector("#reserved-claim-holders"));
    }

    [Fact]
    public async Task Get_ReservedClaimHolders_RendersEachWithALinkToTheirClaimsTab()
    {
        DiagnosticsModel model = AllHealthyModel();
        model.ReservedClaimHolders = new List<ReservedClaimHolder>
        {
            new()
            {
                UserId = UserId.Create("user-42"),
                UserName = "jane.doe",
                ClaimType = "http://schemas.microsoft.com/ws/2008/06/identity/claims/role",
                ClaimValue = "SysAdmin"
            }
        };

        HttpClient httpClient = CreateClient(MockService(model));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        Assert.Null(document.QuerySelector("#reserved-claims-empty"));

        IElement? list = document.QuerySelector("#reserved-claim-holders");
        Assert.NotNull(list);
        Assert.Contains("jane.doe", list!.TextContent);
        Assert.Contains("SysAdmin", list.TextContent);

        IElement? link = list.QuerySelector("a");
        Assert.NotNull(link);
        Assert.Contains("user-42", link!.GetAttribute("href"));
        Assert.Contains("tab=claims", link.GetAttribute("href"));
        Assert.Null(document.QuerySelector("#reserved-claim-holders-truncated"));
    }

    [Fact]
    public async Task Get_TruncatedReservedClaimHolders_RendersTruncationNoticeWithTotalCount()
    {
        DiagnosticsModel model = AllHealthyModel();
        model.ReservedClaimHolders = new List<ReservedClaimHolder>
        {
            new()
            {
                UserId = UserId.Create("user-42"),
                UserName = "jane.doe",
                ClaimType = "role",
                ClaimValue = "SysAdmin"
            }
        };
        model.TotalReservedClaimHolders = 250;

        HttpClient httpClient = CreateClient(MockService(model));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.Null(document.QuerySelector("#reserved-claims-empty"));

        IElement? notice = document.QuerySelector("#reserved-claim-holders-truncated");
        Assert.NotNull(notice);
        Assert.Contains("Showing 1 of 250", notice!.TextContent);
        Assert.NotNull(document.QuerySelector("#reserved-claim-holders"));
    }

    [Fact]
    public async Task GetAdminDashboard_UsesDashboardCountPathAndDisplaysTotalCountWithoutHolderRows()
    {
        DiagnosticsModel model = AllHealthyModel();
        model.TotalReservedClaimHolders = 150;
        model.ReservedClaimHolders = [];

        var mock = new Mock<IDiagnosticsService>();
        mock.Setup(s => s.GetDashboardDiagnosticsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(model);

        HttpClient httpClient = CreateClient(mock.Object);

        HttpResponseMessage response = await httpClient.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? alert = document.QuerySelector("#dashboard-alert");
        Assert.NotNull(alert);
        Assert.Contains("150 users holding unauthorized reserved claim types.", alert!.TextContent);

        mock.Verify(s => s.GetDashboardDiagnosticsAsync(It.IsAny<CancellationToken>()), Times.Once);
        mock.Verify(s => s.GetDiagnosticsAsync(It.IsAny<CancellationToken>()), Times.Never);
        mock.Verify(s => s.GetDiagnosticsAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Get_RendersInsideAdminLayoutShell()
    {
        HttpClient httpClient = CreateClient(MockService(AllHealthyModel()));

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        Assert.NotNull(document.QuerySelector("aside.sidebar"));
    }
}