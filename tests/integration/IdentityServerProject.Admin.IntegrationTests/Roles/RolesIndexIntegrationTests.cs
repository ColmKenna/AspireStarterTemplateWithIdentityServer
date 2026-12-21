using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Validation;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Roles;

public class RolesIndexIntegrationTests(AdminPageFactory<IRoleService> fixture) : IClassFixture<AdminPageFactory<IRoleService>>
{
    private HttpClient CreateClient(IRoleService roleService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(roleService, allowAutoRedirect);

    [Fact]
    public async Task Should_RenderRolesTable_When_GetWithRolesIndex()
    {
        var mock = new Mock<IRoleService>();
        mock.Setup(s => s.GetRolesAsync(It.IsAny<ListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListResult<RoleListItem>
            {
                Items = new List<RoleListItem>
                {
                    new() { Id = RoleId.Create("role-1"), Name = "SysAdmin", IsProtected = true },
                    new() { Id = RoleId.Create("role-2"), Name = "Operator", IsProtected = false }
                },
                TotalCount = 2,
                PageNumber = 1,
                PageSize = 10
            });

        using HttpClient client = CreateClient(mock.Object);
        using HttpResponseMessage response = await client.GetAsync("/Admin/Roles");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        IHtmlCollection<IElement> rows = document.QuerySelectorAll("ck-responsive-row");
        Assert.True(rows.Length >= 2);
    }

    [Fact]
    public async Task Should_RenderForm_When_GetWithRolesCreate()
    {
        var mock = new Mock<IRoleService>();
        using HttpClient client = CreateClient(mock.Object);

        using HttpResponseMessage response = await client.GetAsync("/Admin/Roles/Create");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        Assert.NotNull(document.QuerySelector("input[name='Input.Name']"));
    }

    [Fact]
    public async Task Should_RedirectToIndex_When_PostWithRolesCreateValidInput()
    {
        var mock = new Mock<IRoleService>();
        mock.Setup(s => s.CreateRoleAsync(It.IsAny<RoleCreateInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RoleCreateResult.Succeeded(RoleId.Create("role-new")));

        using HttpClient client = CreateClient(mock.Object, false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(client, "/Admin/Roles/Create");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Roles/Create");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.Name"] = "SupportEngineer"
        });

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Roles", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Should_RedirectWithStatus_When_PostWithRolesDeleteValidRole()
    {
        var mock = new Mock<IRoleService>();
        mock.Setup(s => s.GetRolesAsync(It.IsAny<ListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ListResult<RoleListItem>
            {
                Items = new List<RoleListItem>
                {
                    new() { Id = RoleId.Create("role-custom"), Name = "CustomRole", IsProtected = false }
                },
                TotalCount = 1,
                PageNumber = 1,
                PageSize = 10
            });
        mock.Setup(s => s.DeleteRoleAsync(RoleId.Create("role-custom"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        using HttpClient client = CreateClient(mock.Object, false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(client, "/Admin/Roles");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Roles?id=role-custom&handler=Delete");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        });

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Roles?PageNumber=1", response.Headers.Location?.OriginalString);
        mock.Verify(s => s.DeleteRoleAsync(RoleId.Create("role-custom"), It.IsAny<CancellationToken>()), Times.Once);
    }
}