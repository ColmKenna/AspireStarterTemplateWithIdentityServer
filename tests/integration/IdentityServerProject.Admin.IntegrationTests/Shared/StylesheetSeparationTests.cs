using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

/// <summary>
///     Each surface loads the shared stylesheet plus its own, and neither loads the other's.
///     shared.css must come first: the public and admin sheets build on its tokens and reset.
/// </summary>
public class StylesheetSeparationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>
{
    private async Task<string[]> StylesheetsAsync(string url, string? identity = null)
    {
        var factory = fixture;
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        if (identity is not null) client.DefaultRequestHeaders.Add("X-Test-Auth", identity);

        using HttpResponseMessage response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        string html = await response.Content.ReadAsStringAsync();
        IDocument document = await context.OpenAsync(request => request.Content(html));

        return document.QuerySelectorAll("link[rel=stylesheet]")
            .Select(link => link.GetAttribute("href")!.Split('?')[0])
            .ToArray();
    }

    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/Logout")]
    [InlineData("/Account/AccessDenied")]
    [InlineData("/Error")]
    public async Task Should_LoadSharedThenPublicAndNotAdmin_When_PublicPage(string url)
    {
        string[] sheets = await StylesheetsAsync(url, "anonymous");

        Assert.Equal(new[] { "/css/shared.css", "/css/public.css" }, sheets);
    }

    [Theory]
    [InlineData("/Admin")]
    [InlineData("/Admin/Clients")]
    [InlineData("/Admin/Users/Create")]
    public async Task Should_LoadSharedThenAdminAndNotPublic_When_AdminPage(string url)
    {
        string[] sheets = await StylesheetsAsync(url);

        Assert.Equal(new[] { "/css/shared.css", "/css/admin.css" }, sheets);
    }
}
