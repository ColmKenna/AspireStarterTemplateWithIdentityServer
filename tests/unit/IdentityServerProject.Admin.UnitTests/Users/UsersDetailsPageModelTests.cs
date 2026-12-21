using System.Security.Claims;
using IdentityServerProject.Pages.Admin.Users;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Users;

public class UsersDetailsPageModelTests
{
    private static DetailsModel CreateModel(Mock<IUserDetailsService> service, string? currentUserId = "admin")
    {
        var httpContext = new DefaultHttpContext();
        httpContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            currentUserId == null
                ? Array.Empty<Claim>()
                : new[] { new Claim(ClaimTypes.NameIdentifier, currentUserId) },
            "test"));

        var modelState = new ModelStateDictionary();
        var actionContext = new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), modelState);
        var pageContext = new PageContext(actionContext)
        {
            ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
        };

        return new DetailsModel(service.Object)
        {
            PageContext = pageContext,
            TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>())
        };
    }

    [Fact]
    public async Task Should_RedirectWithDefaultErrorMessage_When_OnPostUnlockWithFailureWithoutServiceErrors()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.UnlockUserAsync(UserId.Create("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserUnlockResult(UserUnlockStatus.Failed, Array.Empty<string>()));
        DetailsModel model = CreateModel(service);
        model.Id = "user-1";

        IActionResult result = await model.OnPostUnlockAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("overview", redirect.RouteValues!["tab"]);
        Assert.Equal("Unable to unlock the user account.", model.ErrorMessage);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostAddRoleWithMissingRole()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.AddRoleAsync(UserId.Create("user-1"), "missing-role", It.IsAny<CancellationToken>()))
            .ReturnsAsync(RoleChangeResult.Failed("Role not found."));
        DetailsModel model = CreateModel(service);
        model.Id = "user-1";

        IActionResult result = await model.OnPostAddRoleAsync("missing-role", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Should_RedirectToAccessWithServiceError_When_OnPostRevokeUserAccessWithServiceFailure()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s =>
                s.RevokeUserAccessAsync(new UserActionContext(UserId.Create("user-1"), UserId.Create("admin")),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserAccessRevokeResult.Failed("The current administrator cannot revoke their own access."));
        DetailsModel model = CreateModel(service);
        model.Id = "user-1";

        IActionResult result = await model.OnPostRevokeUserAccessAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("access", redirect.RouteValues!["tab"]);
        Assert.Equal("The current administrator cannot revoke their own access.", model.ErrorMessage);
    }

    [Fact]
    public async Task Should_RedirectWithoutCallingService_When_OnPostDeleteInvalidConfirmation()
    {
        var service = new Mock<IUserDetailsService>();
        DetailsModel model = CreateModel(service);
        model.Id = "user-1";
        model.DeleteConfirmation = "delete";

        IActionResult result = await model.OnPostDeleteAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("danger", redirect.RouteValues!["tab"]);
        Assert.Equal("Type DELETE exactly to confirm permanent deletion.", model.ErrorMessage);
        service.Verify(s => s.DeleteUserAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_PrepareUnassignedRolesInAllRolesOrder_When_OnGet()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserDetailsModel
            {
                Id = "user-1",
                UserName = "jane",
                AllRoles = new List<string> { "SysAdmin", "Support", "Auditor", "Billing" },
                AssignedRoles = new List<string> { "Support", "Billing" }
            });

        DetailsModel model = CreateModel(service);
        model.Id = "user-1";

        await model.OnGetAsync(CancellationToken.None);

        Assert.Equal(new[] { "SysAdmin", "Auditor" }, model.UnassignedRoles);
    }

    [Fact]
    public async Task Should_OfferNone_When_OnGetWithEveryRoleAssigned()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserDetailsModel
            {
                Id = "user-1",
                UserName = "jane",
                AllRoles = new List<string> { "SysAdmin" },
                AssignedRoles = new List<string> { "SysAdmin" }
            });

        DetailsModel model = CreateModel(service);
        model.Id = "user-1";

        await model.OnGetAsync(CancellationToken.None);

        Assert.Empty(model.UnassignedRoles);
    }

    [Fact]
    public async Task Should_ReturnWithStatus_When_OnPostRemoveRoleWithSuccess()
    {
        var service = new Mock<IUserDetailsService>(MockBehavior.Strict);
        service.Setup(s => s.RemoveRoleAsync(UserId.Create("user-1"), "Reader", default)).ReturnsAsync(RoleChangeResult.Succeeded());
        var model = CreateModel(service);
        model.Id = "user-1";

        var redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostRemoveRoleAsync("Reader", default));

        Assert.Equal("roles", redirect.RouteValues!["tab"]);
        Assert.Equal("Role 'Reader' removed.", model.StatusMessage);
        service.Verify(s => s.RemoveRoleAsync(UserId.Create("user-1"), "Reader", default), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnWithStatus_When_OnPostAddClaimWithSuccess()
    {
        var service = new Mock<IUserDetailsService>(MockBehavior.Strict);
        service.Setup(s => s.AddClaimAsync(UserId.Create("user-1"), new UserClaim("dept", "Sales"), default)).ReturnsAsync(ClaimChangeResult.Succeeded());
        var model = CreateModel(service);
        model.Id = "user-1";

        var redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostAddClaimAsync("dept", "Sales", default));

        Assert.Equal("claims", redirect.RouteValues!["tab"]);
        Assert.Equal("Claim added.", model.StatusMessage);
        service.Verify(s => s.AddClaimAsync(UserId.Create("user-1"), new UserClaim("dept", "Sales"), default), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnWithStatus_When_OnPostRemoveClaimWithSuccess()
    {
        var service = new Mock<IUserDetailsService>(MockBehavior.Strict);
        service.Setup(s => s.RemoveClaimAsync(UserId.Create("user-1"), new UserClaim("dept", "Sales"), default)).ReturnsAsync(ClaimChangeResult.Succeeded());
        var model = CreateModel(service);
        model.Id = "user-1";

        var redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostRemoveClaimAsync("dept", "Sales", default));

        Assert.Equal("claims", redirect.RouteValues!["tab"]);
        Assert.Equal("Claim removed.", model.StatusMessage);
        service.Verify(s => s.RemoveClaimAsync(UserId.Create("user-1"), new UserClaim("dept", "Sales"), default), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnWithStatus_When_OnPostSuspendWithSuccess()
    {
        var service = new Mock<IUserDetailsService>(MockBehavior.Strict);
        service.Setup(s => s.SuspendUserAsync(new UserActionContext(UserId.Create("user-1"), UserId.Create("admin")), default)).ReturnsAsync(UserSuspendResult.Succeeded());
        var model = CreateModel(service);
        model.Id = "user-1";

        var redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostSuspendAsync(default));

        Assert.Equal("danger", redirect.RouteValues!["tab"]);
        Assert.Equal("User account has been suspended indefinitely.", model.StatusMessage);
        service.Verify(s => s.SuspendUserAsync(new UserActionContext(UserId.Create("user-1"), UserId.Create("admin")), default), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnWithStatus_When_OnPostDeleteWithSuccess()
    {
        var service = new Mock<IUserDetailsService>(MockBehavior.Strict);
        service.Setup(s => s.DeleteUserAsync(new UserActionContext(UserId.Create("user-1"), UserId.Create("admin")), default)).ReturnsAsync(UserDeleteResult.Succeeded());
        var model = CreateModel(service);
        model.Id = "user-1";
        model.DeleteConfirmation = "DELETE";

        var redirect = Assert.IsType<RedirectToPageResult>(await model.OnPostDeleteAsync(default));

        Assert.Equal("./Index", redirect.PageName);
        Assert.Equal("User account was successfully deleted.", model.StatusMessage);
        service.Verify(s => s.DeleteUserAsync(new UserActionContext(UserId.Create("user-1"), UserId.Create("admin")), default), Times.Once);
    }
}
