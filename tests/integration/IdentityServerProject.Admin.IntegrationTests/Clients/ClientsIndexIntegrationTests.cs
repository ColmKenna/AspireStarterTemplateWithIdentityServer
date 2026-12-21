using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

/// <summary>
///     Full HTTP pipeline tests for GET /Admin/Clients, asserting on the rendered HTML via AngleSharp.
///     Each test uses a separate client with <see cref="IClientListService" /> replaced by a
///     mock so the rendered markup is fully controlled and independent of database state.
/// </summary>
public class ClientsIndexIntegrationTests(AdminPageFactory<IClientListService> fixture) : IClassFixture<AdminPageFactory<IClientListService>>
{
    private HttpClient CreateClient(IClientListService clientListService) =>
        fixture.CreatePageClient(clientListService);

    private static IClientListService MockService(ListResult<ClientListItem> result)
    {
        var mock = new Mock<IClientListService>();
        mock.Setup(s => s.GetClientsAsync(It.IsAny<ListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        return mock.Object;
    }

    private static ListResult<ClientListItem> EmptyResult(int pageNumber = 1, int pageSize = 10) => new()
    {
        Items = Array.Empty<ClientListItem>(),
        TotalCount = 0,
        PageNumber = pageNumber,
        PageSize = pageSize
    };

    private static ClientListItem MakeItem(string suffix, bool enabled = true) => new()
    {
        ClientId = $"client-{suffix}",
        ClientName = $"Client {suffix}",
        ClientType = "Authorization Code",
        Enabled = enabled
    };

    // ---------- Step 1: navigation shell & routing ----------

    [Fact]
    public async Task Should_RenderAdminLayoutSidebarWithClientsNavItemActive_When_Get()
    {
        using HttpClient client = CreateClient(MockService(EmptyResult()));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        Assert.NotNull(document.QuerySelector("aside.sidebar"));
        IElement? navItem = document.QuerySelector("a[href*='/Admin/Clients']");
        Assert.NotNull(navItem);
        Assert.Contains("active", navItem!.ClassList);
    }

    [Fact]
    public async Task Should_RenderPageTitleAndSubtitle_When_Get()
    {
        using HttpClient client = CreateClient(MockService(EmptyResult()));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Clients", document.QuerySelector("h1.page-title")?.TextContent.Trim());
        Assert.Equal(
            "OAuth/OIDC client applications registered with IdentityServer",
            document.QuerySelector("p.page-sub")?.TextContent.Trim());
    }

    // ---------- Step 2: tabular representation ----------

    [Fact]
    public async Task Should_RenderTableColumnHeaders_When_Get()
    {
        using HttpClient client = CreateClient(MockService(EmptyResult()));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        var headers = document.QuerySelectorAll("ck-responsive-col-head").Select(h => h.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "Name", "Client ID", "Type", "Status", "Actions" }, headers);
    }

    [Fact]
    public async Task Should_RenderOneRowPerClientWithMappedData_When_GetWithClientsExist()
    {
        var result = new ListResult<ClientListItem>
        {
            Items = new[] { MakeItem("alpha"), MakeItem("beta") },
            TotalCount = 2,
            PageNumber = 1,
            PageSize = 10
        };
        using HttpClient client = CreateClient(MockService(result));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        IHtmlCollection<IElement> rows = document.QuerySelectorAll("ck-responsive-row");
        Assert.Equal(2, rows.Length);

        string firstRowText = rows[0].TextContent;
        Assert.Contains("Client alpha", firstRowText);
        Assert.Contains("client-alpha", firstRowText);
        Assert.Contains("Authorization Code", firstRowText);
    }

    [Fact]
    public async Task Should_RenderEnabledStatusBadge_When_GetWithClientEnabled()
    {
        var result = new ListResult<ClientListItem>
        {
            Items = new[] { MakeItem("on") },
            TotalCount = 1,
            PageNumber = 1,
            PageSize = 10
        };
        using HttpClient client = CreateClient(MockService(result));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        IElement? badge = document.QuerySelector(".status-badge");
        Assert.NotNull(badge);
        Assert.Contains("Enabled", badge!.TextContent);
        Assert.Contains("enabled", badge.ClassList);
    }

    [Fact]
    public async Task Should_RenderDisabledStatusBadge_When_GetWithClientDisabled()
    {
        var result = new ListResult<ClientListItem>
        {
            Items = new[] { MakeItem("off", false) },
            TotalCount = 1,
            PageNumber = 1,
            PageSize = 10
        };
        using HttpClient client = CreateClient(MockService(result));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        IElement? badge = document.QuerySelector(".status-badge");
        Assert.NotNull(badge);
        Assert.Contains("Disabled", badge!.TextContent);
        Assert.Contains("disabled", badge.ClassList);
    }

    // ---------- Step 3: filter, pagination, empty state ----------

    [Fact]
    public async Task Should_RenderEmptyStateMessage_When_GetWithNoClientsExist()
    {
        using HttpClient client = CreateClient(MockService(EmptyResult()));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        IElement? emptyState = document.QuerySelector(".empty-state");
        Assert.NotNull(emptyState);
        Assert.Empty(document.QuerySelectorAll("ck-responsive-row"));
    }

    [Fact]
    public async Task Should_FallBackToClientIdInTitleLink_When_GetWithBlankClientName()
    {
        var result = new ListResult<ClientListItem>
        {
            Items = new[]
            {
                new ClientListItem
                {
                    ClientId = "blank-name-client",
                    ClientName = "   ",
                    ClientType = "Machine to Machine",
                    Enabled = true
                }
            },
            TotalCount = 1,
            PageNumber = 1,
            PageSize = 10
        };
        using HttpClient client = CreateClient(MockService(result));

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        IElement? titleLink = document.QuerySelector("a.client-title-link");
        Assert.NotNull(titleLink);
        Assert.Equal("blank-name-client", titleLink!.TextContent.Trim());
    }
}