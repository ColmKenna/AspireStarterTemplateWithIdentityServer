using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     Verifies _AdminLayout's sidebar active-link highlighting (WI-02) uses robust route-prefix
///     matching against Razor Pages route data, rather than page-title string matching or a
///     single hardcoded section special case.
/// </summary>
public class AdminLayoutNavigationTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;
    private readonly HttpClient _client;

    public AdminLayoutNavigationTests(AdminWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private static string? ActiveNavTip(IDocument document)
    {
        var activeItems = document.QuerySelectorAll("a.nav-item.active").ToList();
        Assert.Single(activeItems);
        return activeItems[0].GetAttribute("data-tip");
    }

    [Fact]
    public async Task Should_HighlightClientsNavItem_When_GetWithClientsListPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Clients", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_StillHighlightClientsNavItem_When_GetWithClientsSubPage()
    {
        // Exercises prefix matching beyond the exact Index page (the card's own example is
        // /Admin/Clients/Secrets, which needs a seeded client id; Create needs none).
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Clients/Create");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Clients", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_HighlightUsersNavItem_When_GetWithUsersEditorSubPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Users/Create");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Users", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_HighlightApiScopesNotApiResources_When_GetWithApiScopesPage()
    {
        // Regression guard: "/Admin/ApiScopes" starts with "/Admin/Apis" as a raw string
        // (case-insensitive "ApiS..." vs "Apis"), which a naive StartsWith prefix check
        // would incorrectly treat as a match for the "API Resources" section too.
        using HttpResponseMessage response = await _client.GetAsync("/Admin/ApiScopes");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("API Scopes", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_HighlightDiagnosticsNavItem_When_GetWithDiagnosticsPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Diagnostics");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Diagnostics", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_HighlightRolesNavItem_When_GetWithRolesPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Roles");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Roles", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_HighlightKeysNavItem_When_GetWithKeysPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Keys");
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal("Signing Keys", ActiveNavTip(document));
    }

    [Fact]
    public async Task Should_RenderNonInteractiveSidebarUserWithCollapsedSidebarTooltipScope_When_GetWithAdminPage()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Clients");
        IDocument document = await GetDocumentAsync(response);

        Assert.Null(document.QuerySelector("button.side-user"));

        IElement? sideUser = document.QuerySelector("div.side-user");
        Assert.NotNull(sideUser);
        Assert.Equal("collapsed-sidebar", sideUser!.GetAttribute("data-tip-scope"));
        string? tip = sideUser.GetAttribute("data-tip");
        Assert.False(string.IsNullOrWhiteSpace(tip));
        Assert.Null(sideUser.GetAttribute("aria-label"));
        Assert.Null(sideUser.GetAttribute("tabindex"));

        IElement? srPrefix = sideUser.QuerySelector(".visually-hidden");
        Assert.NotNull(srPrefix);
        Assert.Equal("Signed in as", srPrefix!.TextContent.Trim());

        IElement? nameLabel = sideUser.QuerySelector(".name.label");
        Assert.NotNull(nameLabel);
        Assert.Equal(tip, nameLabel!.TextContent.Trim());

        IHtmlCollection<IElement> navItems = document.QuerySelectorAll("aside.sidebar nav a.nav-item[data-tip]");
        Assert.NotEmpty(navItems);
        Assert.All(navItems, item => Assert.Equal("collapsed-sidebar", item.GetAttribute("data-tip-scope")));
    }

    [Fact]
    public async Task Should_RenderSidebarAndBurgerToggle_When_GetWithAdminPageAsSysAdmin()
    {
        using HttpResponseMessage response = await _client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? sidebar = document.GetElementById("sidebar");
        IElement? burger = document.GetElementById("burger");

        Assert.NotNull(sidebar);
        Assert.NotNull(burger);
        Assert.Equal("sidebar", burger.GetAttribute("aria-controls"));
    }

    [Fact]
    public async Task Should_OmitSidebarAndBurgerToggle_When_GetWithAdminPageAsNonSysAdmin()
    {
        using WebApplicationFactory<Program> factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.PostConfigure<AuthorizationOptions>(options =>
                {
                    options.AddPolicy("SysAdminOnly", policy => policy.RequireAuthenticatedUser());
                });
            });
        });

        using HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Auth", "non-admin");

        using HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        Assert.Null(document.GetElementById("sidebar"));
        Assert.Null(document.GetElementById("sidebarBackdrop"));
        Assert.Null(document.GetElementById("burger"));
    }
}