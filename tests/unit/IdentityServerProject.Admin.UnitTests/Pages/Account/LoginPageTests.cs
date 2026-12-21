using Duende.IdentityServer.Events;
using Duende.IdentityServer.Services;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Pages.Account;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using Moq;
using SignInResult = Microsoft.AspNetCore.Identity.SignInResult;

namespace IdentityServerProject.Admin.UnitTests.Pages.Account;

public class LoginPageTests
{
    private const string TestUsername = "alice";
    private const string TestPassword = "Password123!";

    [Fact]
    public async Task Should_LookupUserOnceAndRedirectHome_When_ValidCredentialsAndNoReturnUrl()
    {
        ApplicationUser user = new() { Id = "user-123", UserName = TestUsername };
        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> _,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();

        mockUserManager
            .Setup(u => u.FindByNameAsync(TestUsername))
            .ReturnsAsync(user);

        mockSignInManager
            .Setup(s => s.PasswordSignInAsync(user, TestPassword, false, true))
            .ReturnsAsync(SignInResult.Success);

        IActionResult result = await pageModel.OnPostAsync(returnUrl: null);

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal("~/", redirect.Url);
        Assert.Null(pageModel.ErrorMessage);

        mockUserManager.Verify(u => u.FindByNameAsync(TestUsername), Times.Once);
        mockSignInManager.Verify(s => s.PasswordSignInAsync(user, TestPassword, false, true), Times.Once);
        mockSignInManager.Verify(
            s => s.PasswordSignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()),
            Times.Never);
        mockEvents.Verify(
            e => e.RaiseAsync(
                It.Is<UserLoginSuccessEvent>(ev =>
                    ev.Username == TestUsername &&
                    ev.SubjectId == user.Id &&
                    ev.DisplayName == TestUsername),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_RedirectToReturnUrl_When_ValidCredentialsAndInteractionReturnUrlIsValid()
    {
        ApplicationUser user = new() { Id = "user-456", UserName = TestUsername };
        const string returnUrl = "/connect/authorize/callback?client_id=web";

        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> mockInteraction,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();

        mockUserManager
            .Setup(u => u.FindByNameAsync(TestUsername))
            .ReturnsAsync(user);

        mockSignInManager
            .Setup(s => s.PasswordSignInAsync(user, TestPassword, false, true))
            .ReturnsAsync(SignInResult.Success);

        mockInteraction
            .Setup(i => i.IsValidReturnUrl(returnUrl))
            .Returns(true);

        IActionResult result = await pageModel.OnPostAsync(returnUrl);

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal(returnUrl, redirect.Url);
        mockUserManager.Verify(u => u.FindByNameAsync(TestUsername), Times.Once);
        mockEvents.Verify(
            e => e.RaiseAsync(
                It.Is<UserLoginSuccessEvent>(ev => ev.SubjectId == user.Id),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task Should_ReturnPageWithErrorAndSkipPasswordSignIn_When_UserIsNotFound()
    {
        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> _,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();

        mockUserManager
            .Setup(u => u.FindByNameAsync(TestUsername))
            .ReturnsAsync((ApplicationUser?)null);

        IActionResult result = await pageModel.OnPostAsync(returnUrl: null);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Invalid username or password.", pageModel.ErrorMessage);

        mockUserManager.Verify(u => u.FindByNameAsync(TestUsername), Times.Once);
        mockSignInManager.Verify(
            s => s.PasswordSignInAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()),
            Times.Never);
        mockSignInManager.Verify(
            s => s.PasswordSignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()),
            Times.Never);
        mockEvents.Verify(
            e => e.RaiseAsync(
                It.Is<UserLoginFailureEvent>(ev => ev.Username == TestUsername),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    public static TheoryData<SignInResult> NonSuccessSignInResults =>
    [
        SignInResult.Failed,
        SignInResult.LockedOut,
        SignInResult.NotAllowed
    ];

    [Theory]
    [MemberData(nameof(NonSuccessSignInResults))]
    public async Task Should_ReturnPageWithErrorAndLookupUserOnce_When_PasswordSignInDoesNotSucceed(
        SignInResult signInResult)
    {
        ApplicationUser user = new() { Id = "user-789", UserName = TestUsername };
        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> _,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();

        mockUserManager
            .Setup(u => u.FindByNameAsync(TestUsername))
            .ReturnsAsync(user);

        mockSignInManager
            .Setup(s => s.PasswordSignInAsync(user, TestPassword, false, true))
            .ReturnsAsync(signInResult);

        IActionResult result = await pageModel.OnPostAsync(returnUrl: null);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Invalid username or password.", pageModel.ErrorMessage);

        mockUserManager.Verify(u => u.FindByNameAsync(TestUsername), Times.Once);
        mockSignInManager.Verify(s => s.PasswordSignInAsync(user, TestPassword, false, true), Times.Once);
        mockSignInManager.Verify(
            s => s.PasswordSignInAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()),
            Times.Never);
        mockEvents.Verify(
            e => e.RaiseAsync(
                It.Is<UserLoginFailureEvent>(ev => ev.Username == TestUsername),
                It.IsAny<CancellationToken>()),
            Times.Once);
        mockEvents.Verify(
            e => e.RaiseAsync(It.IsAny<UserLoginSuccessEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_AskForCodeAndKeepReturnUrl_When_UserHasTwoFactorSignIn()
    {
        ApplicationUser user = new() { Id = "user-2fa", UserName = TestUsername };
        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> _,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();
        mockUserManager.Setup(u => u.FindByNameAsync(TestUsername)).ReturnsAsync(user);
        mockSignInManager.Setup(s => s.PasswordSignInAsync(user, TestPassword, false, true))
            .ReturnsAsync(SignInResult.TwoFactorRequired);

        IActionResult result = await pageModel.OnPostAsync("/connect/authorize/callback");

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./TwoFactor", redirect.PageName);
        Assert.Equal("/connect/authorize/callback", redirect.RouteValues!["returnUrl"]);
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<Event>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_ReturnPageWithoutLookup_When_ModelStateIsInvalid()
    {
        (LoginModel pageModel, Mock<UserManager<ApplicationUser>> mockUserManager,
            Mock<SignInManager<ApplicationUser>> mockSignInManager,
            Mock<IIdentityServerInteractionService> _,
            Mock<IEventService> mockEvents,
            Mock<IUrlHelper> _) = CreatePageModel();

        pageModel.ModelState.AddModelError("Input.Username", "Required");

        IActionResult result = await pageModel.OnPostAsync(returnUrl: null);

        Assert.IsType<PageResult>(result);
        mockUserManager.Verify(u => u.FindByNameAsync(It.IsAny<string>()), Times.Never);
        mockSignInManager.Verify(
            s => s.PasswordSignInAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<bool>()),
            Times.Never);
        mockEvents.Verify(
            e => e.RaiseAsync(It.IsAny<Event>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private static (
        LoginModel PageModel,
        Mock<UserManager<ApplicationUser>> MockUserManager,
        Mock<SignInManager<ApplicationUser>> MockSignInManager,
        Mock<IIdentityServerInteractionService> MockInteraction,
        Mock<IEventService> MockEvents,
        Mock<IUrlHelper> MockUrlHelper) CreatePageModel()
    {
        var mockUserManager = new Mock<UserManager<ApplicationUser>>(
            new Mock<IUserStore<ApplicationUser>>().Object,
            null!, null!, null!, null!, null!, null!, null!, null!);

        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            mockUserManager.Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();
        var mockUrlHelper = new Mock<IUrlHelper>();

        var pageModel = new LoginModel(
            mockSignInManager.Object,
            mockInteraction.Object,
            mockEvents.Object,
            Options.Create(new AccountOptions()),
            Options.Create(new EmailOptions()))
        {
            Input = new LoginModel.InputModel
            {
                Username = TestUsername,
                Password = TestPassword
            },
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Url = mockUrlHelper.Object
        };

        return (pageModel, mockUserManager, mockSignInManager, mockInteraction, mockEvents, mockUrlHelper);
    }
}
