using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using IdentityServerProject.Services.Diagnostics;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminDashboardIntegrationTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClientWithDiagnostics(DiagnosticsModel diagnostics)
    {
        var baseFactory = new AdminWebFactory();
        _disposables.Add(baseFactory);

        var mock = new Mock<IDiagnosticsService>();
        mock.Setup(s => s.GetDashboardDiagnosticsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(diagnostics);

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(mock.Object); });
        });
        _disposables.Add(factory);

        return factory.CreateClient();
    }

    private static async Task<IDocument> GetDocumentAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return await context.OpenAsync(req => req.Content(content));
    }

    [Fact]
    public async Task Get_WithSingleDiagnosticIssue_RendersWarningIconAndSingularIssueLabel()
    {
        var diagnostics = new DiagnosticsModel
        {
            SigningKeyId = null,
            StoreHealth = [new StoreHealthStatus { Name = "Configuration", IsHealthy = true }]
        };

        HttpClient client = CreateClientWithDiagnostics(diagnostics);
        HttpResponseMessage response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? card = document.QuerySelector("#dashboard-card-diagnostics");
        Assert.NotNull(card);
        Assert.Contains("dashboard-card--warning", card!.ClassList);

        IElement? badge = card.QuerySelector(".card-badge");
        Assert.NotNull(badge);
        Assert.NotNull(badge!.QuerySelector("svg.card-badge-icon[aria-hidden='true']"));
        Assert.Contains("Warning:", badge.QuerySelector(".visually-hidden")?.TextContent);
        Assert.Contains("1 issue", badge.TextContent);
        Assert.DoesNotContain("1 issues", badge.TextContent);
    }

    [Fact]
    public async Task Get_WithMultipleDiagnosticIssues_RendersPluralIssuesLabel()
    {
        var diagnostics = new DiagnosticsModel
        {
            SigningKeyId = null,
            StoreHealth =
            [
                new StoreHealthStatus { Name = "Configuration", IsHealthy = false, Detail = "offline" }
            ]
        };

        HttpClient client = CreateClientWithDiagnostics(diagnostics);
        HttpResponseMessage response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? badge = document.QuerySelector("#dashboard-card-diagnostics .card-badge");
        Assert.NotNull(badge);
        Assert.Contains("2 issues", badge!.TextContent);
    }
}
