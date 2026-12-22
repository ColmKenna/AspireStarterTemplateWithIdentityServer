using IdentityServerProject.Admin.UnitTests.Infrastructure;
using IdentityServerProject.Pages.Admin.Users;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Users;

/// <summary>
///     Unit tests for <see cref="IndexModel" /> handler logic, exercised directly
///     against a mocked <see cref="IUserListService" /> (no HTTP pipeline involved).
/// </summary>
public class UsersIndexPageModelTests
{
    private static Pagination DefaultPagination => Pagination.From(1, TestOptions.PageSize);

    private static ListResult<UserListItem> MakeResult(int pageNumber = 1, int pageSize = 10) => new()
    {
        Items = new[]
        {
            new UserListItem
            {
                Id = UserId.Create("u1"), UserName = "admin@example.com", Email = "admin@example.com",
                FullName = "Sys Admin", IsLockedOut = false, LockoutEnd = null
            }
        },
        TotalCount = 1,
        PageNumber = pageNumber,
        PageSize = pageSize
    };

    [Fact]
    public async Task OnGetAsync_NoQueryParameters_CallsServiceWithNullFilterAndFirstPage()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == null && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeResult());

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        await model.OnGetAsync(CancellationToken.None);

        mock.Verify(
            s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == null && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnGetAsync_FilterSpecified_PassesFilterToService()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == "admin" && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(MakeResult());

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole) { Filter = "admin" };

        await model.OnGetAsync(CancellationToken.None);

        mock.Verify(
            s => s.GetUsersAsync(It.Is<ListQuery>(q => q.Filter == "admin" && q.Pagination == DefaultPagination),
                It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnGetAsync_ServiceReturnsResult_PopulatesUsersProperty()
    {
        ListResult<UserListItem> expected = MakeResult();
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.GetUsersAsync(It.IsAny<ListQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        await model.OnGetAsync(CancellationToken.None);

        Assert.Same(expected, model.Users);
    }

    [Fact]
    public async Task OnPostUnlockAsync_ValidUserId_UnlocksUserAndRedirectsToPage()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(UserId.Create("u1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserUnlockResult.Succeeded);

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        IActionResult result = await model.OnPostUnlockAsync("u1", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.NotNull(model.StatusMessage);
        mock.Verify(s => s.UnlockUserAsync(UserId.Create("u1"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task OnPostUnlockAsync_InvalidUserId_ReturnsNotFound()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(UserId.Create("invalid"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserUnlockResult.NotFound);

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        IActionResult result = await model.OnPostUnlockAsync("invalid", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostUnlockAsync_IdentityOperationFails_ShowsOperatorErrorAndRedirects()
    {
        var mock = new Mock<IUserListService>();
        mock.Setup(s => s.UnlockUserAsync(UserId.Create("u1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserUnlockResult(
                UserUnlockStatus.Failed,
                new[] { "The lockout state could not be updated." }));

        var model = new IndexModel(mock.Object, TestOptions.AdminConsole);

        IActionResult result = await model.OnPostUnlockAsync("u1", CancellationToken.None);

        Assert.IsType<RedirectToPageResult>(result);
        Assert.Contains("could not be updated", model.StatusMessage);
    }
}