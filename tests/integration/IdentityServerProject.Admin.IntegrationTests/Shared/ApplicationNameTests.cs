using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

/// <summary>Pages show <c>Accounts:ApplicationName</c>, so a project can be branded without editing markup.</summary>
public class ApplicationNameTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Theory]
    [InlineData("/Account/Login")]
    [InlineData("/Account/Logout")]
    public async Task Should_ShowApplicationName_When_AccountPage(string url)
    {
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        IDocument page = await GetDocumentAsync(response);

        Assert.EndsWith($" - {AdminWebFactory.ApplicationName}", page.Title);
        Assert.Equal(AdminWebFactory.ApplicationName, page.QuerySelector(".auth-brand-name")?.TextContent);
        Assert.Equal(
            $"Protected by {AdminWebFactory.ApplicationName} authentication",
            page.QuerySelector(".auth-footer-text")?.TextContent);
    }

    [Fact]
    public async Task Should_ShowApplicationName_When_AdminSidebar()
    {
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/Admin");
        response.EnsureSuccessStatusCode();
        IDocument page = await GetDocumentAsync(response);

        Assert.Equal(AdminWebFactory.ApplicationName, page.QuerySelector(".sidebar .brand-name")?.TextContent);
    }
}
