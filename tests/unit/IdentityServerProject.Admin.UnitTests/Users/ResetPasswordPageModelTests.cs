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

public class ResetPasswordPageModelTests
{
    private static UserDisplaySummary Account(string? fullName = "Ada Admin", string userName = "ada") =>
        new(UserId.Create("user-1"), userName, fullName);

    private static ResetPasswordModel CreateModel(Mock<IUserDetailsService> service)
    {
        var httpContext = new DefaultHttpContext();
        var modelState = new ModelStateDictionary();
        var pageContext =
            new PageContext(new ActionContext(httpContext, new RouteData(), new PageActionDescriptor(), modelState))
            {
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), modelState)
            };

        return new ResetPasswordModel(service.Object)
        {
            PageContext = pageContext,
            TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>())
        };
    }

    [Fact]
    public async Task OnGetAsync_ExistingUser_LoadsLightweightSummaryWithoutFullDetails()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.GetUserDisplaySummaryAsync(UserId.Create("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Account(fullName: null, userName: "ada"));
        ResetPasswordModel model = CreateModel(service);
        model.Id = "user-1";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("ada", model.UserNameDisplay);
        service.Verify(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnGetAsync_MissingUser_ReturnsNotFound()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.GetUserDisplaySummaryAsync(UserId.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserDisplaySummary?)null);
        ResetPasswordModel model = CreateModel(service);
        model.Id = "missing";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task OnPostAsync_InvalidModelState_ReloadsDisplayNameWithoutCallingResetService()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.GetUserDisplaySummaryAsync(UserId.Create("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Account());
        ResetPasswordModel model = CreateModel(service);
        model.Id = "user-1";
        model.ModelState.AddModelError("Input.ConfirmPassword", "The password and confirmation password do not match.");

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Ada Admin", model.UserNameDisplay);
        service.Verify(s => s.ResetPasswordAsync(It.IsAny<UserId>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
        service.Verify(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostAsync_ServiceFailure_ReloadsDisplayNameAndAddsTheServiceError()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.ResetPasswordAsync(UserId.Create("user-1"), "new-password", It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasswordResetResult.Failed("The password does not meet the configured policy."));
        service.Setup(s => s.GetUserDisplaySummaryAsync(UserId.Create("user-1"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Account());
        ResetPasswordModel model = CreateModel(service);
        model.Id = "user-1";
        model.Input = new ResetPasswordInputModel { NewPassword = "new-password", ConfirmPassword = "new-password" };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Ada Admin", model.UserNameDisplay);
        Assert.Equal("The password does not meet the configured policy.",
            model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
        service.Verify(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task OnPostAsync_Success_SetsStatusMessageAndRedirectsToDetails()
    {
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.ResetPasswordAsync(UserId.Create("user-1"), "new-password", It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasswordResetResult.Succeeded());
        ResetPasswordModel model = CreateModel(service);
        model.Id = "user-1";
        model.Input = new ResetPasswordInputModel { NewPassword = "new-password", ConfirmPassword = "new-password" };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Details", redirect.PageName);
        Assert.Equal("user-1", redirect.RouteValues!["id"]);
        Assert.Equal("Password has been successfully reset.", model.TempData["StatusMessage"]);
        Assert.False(model.TempData.ContainsKey("WarningMessage"));
    }

    [Fact]
    public async Task OnPostAsync_SuccessWithWarning_ForwardsWarningMessageToTempDataAndRedirectsToDetails()
    {
        const string warning =
            "Password was reset and access was revoked locally, but one or more clients could not be notified.";
        var service = new Mock<IUserDetailsService>();
        service.Setup(s => s.ResetPasswordAsync(UserId.Create("user-1"), "new-password", It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasswordResetResult.Succeeded(warning));
        ResetPasswordModel model = CreateModel(service);
        model.Id = "user-1";
        model.Input = new ResetPasswordInputModel { NewPassword = "new-password", ConfirmPassword = "new-password" };

        IActionResult result = await model.OnPostAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Details", redirect.PageName);
        Assert.Equal("user-1", redirect.RouteValues!["id"]);
        Assert.Equal("Password has been successfully reset.", model.TempData["StatusMessage"]);
        Assert.Equal(warning, model.TempData["WarningMessage"]);
    }
}