using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.AuditLogs;

public class AuditLogsIndexIntegrationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>, IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClientWithMockedService(IAuditLogListService auditLogListService)
    {
        var baseFactory = fixture;

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(auditLogListService); });
        });
        _disposables.Add(factory);

        return factory.CreateClient();
    }

    private static IAuditLogListService MockService(ListResult<AuditLogListItem> result)
    {
        var mock = new Mock<IAuditLogListService>();
        mock.Setup(s =>
                s.GetAuditLogEntriesAsync(It.IsAny<AuditLogFilter>(), It.IsAny<Pagination>(),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        return mock.Object;
    }

    private static ListResult<AuditLogListItem> EmptyResult() => new()
    {
        Items = [],
        TotalCount = 0,
        PageNumber = 1,
        PageSize = 10
    };

    private static AuditLogListItem MakeItem(int id, string actor, string action, string target, string details,
        DateTime timestamp) => new()
    {
        Id = id,
        Timestamp = timestamp,
        ActorName = actor,
        Category = AuditCategory.Create("Test"),
        Action = AuditAction.From(action),
        Outcome = AuditOutcome.Succeeded,
        IsSuccess = true,
        TargetName = target,
        Details = details,
        ActorSubjectId = UserId.Create("actor-subject"),
        TargetId = "target-id",
        ReasonCode = AuditReasonCode.Succeeded,
        CorrelationId = "correlation-id",
        IpAddress = "192.0.2.10",
        OldValuesJson = "{\"Enabled\":false}",
        NewValuesJson = "<script>alert('unsafe')</script>"
    };

    [Fact]
    public async Task Should_Return200AndRenderAuditLogTable_When_GetIndex()
    {
        AuditLogListItem item1 = MakeItem(1, "admin@example.com", "ClientDeleted", "client-1", "Deleted via Admin UI",
            DateTime.UtcNow.AddHours(-1));
        AuditLogListItem item2 = MakeItem(2, "admin2@example.com", "UserUnlocked", "user-2", "Unlocked account",
            DateTime.UtcNow.AddHours(-2));

        IAuditLogListService service = MockService(new ListResult<AuditLogListItem>
        {
            Items = new[] { item1, item2 },
            TotalCount = 2,
            PageNumber = 1,
            PageSize = 10
        });

        using HttpClient client = CreateClientWithMockedService(service);

        using HttpResponseMessage response = await client.GetAsync("/Admin/AuditLogs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        Assert.NotNull(document.QuerySelector("h1.page-title"));
        Assert.Equal("Audit Log", document.QuerySelector("h1.page-title")?.TextContent?.Trim());

        IHtmlCollection<IElement> rows = document.QuerySelectorAll("ck-responsive-row");
        Assert.Equal(2, rows.Length);

        Assert.Contains("admin@example.com", rows[0].TextContent);
        Assert.Contains("ClientDeleted", rows[0].TextContent);
        Assert.Contains("client-1", rows[0].TextContent);
        Assert.Contains("actor-subject", rows[0].TextContent);
        Assert.Contains("correlation-id", rows[0].TextContent);
        Assert.Null(document.QuerySelector(".audit-metadata script"));
        Assert.Contains("<script>", document.QuerySelector(".audit-metadata pre:last-of-type")!.TextContent);

        Assert.Contains("admin2@example.com", rows[1].TextContent);
        Assert.Contains("UserUnlocked", rows[1].TextContent);

        IHtmlCollection<IElement> summaries = document.QuerySelectorAll(".audit-metadata summary");
        Assert.Equal(2, summaries.Length);
        Assert.Equal("for Test / ClientDeleted by admin@example.com",
            summaries[0].QuerySelector(".visually-hidden")?.TextContent.Trim());
        Assert.Equal("for Test / UserUnlocked by admin2@example.com",
            summaries[1].QuerySelector(".visually-hidden")?.TextContent.Trim());
    }

    [Fact]
    public async Task Should_RenderEmptyState_When_GetIndexWithNoItems()
    {
        IAuditLogListService service = MockService(EmptyResult());
        using HttpClient client = CreateClientWithMockedService(service);

        using HttpResponseMessage response = await client.GetAsync("/Admin/AuditLogs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        IElement? emptyState = document.QuerySelector(".empty-state");
        Assert.NotNull(emptyState);
        Assert.Equal("No audit log entries found.", emptyState?.TextContent?.Trim());
    }

    [Fact]
    public async Task Should_RenderStructuredFilterInputs_When_GetIndex()
    {
        IAuditLogListService service = MockService(EmptyResult());
        using HttpClient client = CreateClientWithMockedService(service);

        using HttpResponseMessage response = await client.GetAsync("/Admin/AuditLogs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await context.OpenAsync(req => req.Content(content));

        Assert.NotNull(document.QuerySelector("ck-responsive-table"));
        Assert.NotNull(document.QuerySelector("input[name='Filter.ActorSubjectId']"));
        Assert.NotNull(document.QuerySelector("input[name='Filter.TargetId']"));
        Assert.NotNull(document.QuerySelector("input[name='Filter.Category']"));
        Assert.NotNull(document.QuerySelector("input[name='Filter.Action']"));
        Assert.NotNull(document.QuerySelector("select[name='Filter.Outcome']"));
        Assert.NotNull(document.QuerySelector("input[name='Filter.CorrelationId']"));
        Assert.NotNull(document.QuerySelector("form[method=get]"));
    }

    [Fact]
    public async Task Should_BindStructuredFiltersAndPaginateSeededEntries_When_GetIndexWithRealService()
    {
        // Uses the real DI-registered IAuditLogListService against the SQLite in-memory
        // ApplicationDbContext (no mocking) to exercise the actual GET search + EF Core
        // Skip/Take pagination end to end, per the WI-33 scenario-review test ownership.
        var root = fixture;
        await using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.PostConfigure<IdentityServerProject.Configuration.AdminConsoleOptions>(o => o.DefaultPageSize = 2)));

        string tag = $"audit-e2e-{Guid.NewGuid():N}";

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sp = scope.ServiceProvider;
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            for (int i = 1; i <= 3; i++)
                dbContext.AuditLogEntries.Add(new AuditLogEntry
                {
                    ActorName = $"{tag}-actor",
                    ActorSubjectId = $"{tag}-subject",
                    Category = "Test",
                    IsSuccess = true,
                    Action = $"{tag}-action-{i}",
                    TargetName = $"{tag}-target-{i}",
                    Details = $"{tag}-details-{i}",
                    Timestamp = DateTime.UtcNow.AddMinutes(-i)
                });
            dbContext.AuditLogEntries.Add(new AuditLogEntry
            {
                ActorName = "unrelated-actor",
                ActorSubjectId = "unrelated-subject",
                Category = "Test",
                IsSuccess = true,
                Action = "unrelated-action",
                Timestamp = DateTime.UtcNow
            });
            await dbContext.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient();

        HttpResponseMessage page1Response =
            await client.GetAsync(
                $"/Admin/AuditLogs?Filter.ActorSubjectId={tag}-subject&Filter.Category=Test&PageNumber=1");
        Assert.Equal(HttpStatusCode.OK, page1Response.StatusCode);

        string page1Content = await page1Response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument page1Document = await context.OpenAsync(req => req.Content(page1Content));

        IHtmlCollection<IElement> page1Rows = page1Document.QuerySelectorAll("ck-responsive-row");
        Assert.Equal(2, page1Rows.Length);
        Assert.Contains($"{tag}-action-1", page1Rows[0].TextContent);
        Assert.Contains($"{tag}-action-2", page1Rows[1].TextContent);
        var next = page1Document.QuerySelectorAll("a[href]").Select(a => a.GetAttribute("href")!)
            .First(url => url.Contains("PageNumber=2", StringComparison.OrdinalIgnoreCase));
        Assert.Contains($"Filter.ActorSubjectId={tag}-subject", next);
        Assert.Contains("Filter.Category=Test", next);
        using var second = await client.GetAsync(next);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        string html = await second.Content.ReadAsStringAsync();
        var page2 = await context.OpenAsync(req => req.Content(html));
        Assert.Contains($"{tag}-action-3", Assert.Single(page2.QuerySelectorAll("ck-responsive-row")).TextContent);
    }
}
