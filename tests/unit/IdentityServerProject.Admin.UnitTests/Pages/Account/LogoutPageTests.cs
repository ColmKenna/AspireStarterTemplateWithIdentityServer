using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using IdentityServerProject.Pages.Account;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Pages.Account;

public class LogoutPageTests
{
    [Fact]
    public async Task Should_ReturnPageResultWithIFrameUrl_When_OnPostWithSignOutIFrameUrlExists()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-123";
        string expectedIFrameUrl = "https://client.local/signout-oidc";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest(expectedIFrameUrl, new LogoutMessage { PostLogoutRedirectUri = "https://client.local/after" }));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(expectedIFrameUrl, pageModel.SignOutIFrameUrl);
        Assert.False(pageModel.ShowLogoutPrompt);
    }

    [Fact]
    public async Task Should_RedirectToUri_When_OnPostWithNoSignOutIFrameUrlAndPostLogoutRedirectUriExists()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-456";
        string redirectUri = "https://client.local/post-logout";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest((string?)null!, new LogoutMessage { PostLogoutRedirectUri = redirectUri }));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal(redirectUri, redirect.Url);
    }

    [Fact]
    public async Task Should_ReturnPageResult_When_OnPostWithNoIFrameAndNoRedirectUri()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-789";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest((string?)null!, (LogoutMessage?)null));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Null(pageModel.SignOutIFrameUrl);
        Assert.False(pageModel.ShowLogoutPrompt);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Should_SkipConfirmationOnlyForTrustedLogout_When_AuthenticatedUserRequestsLogout(
        bool authenticated, bool hasContext, bool trusted)
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        var context = new DefaultHttpContext();
        if (authenticated)
            context.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new("sub", "user-1"), new("name", "Alice")], "test"));
        string? id = hasContext ? "logout" : null;
        if (hasContext)
            mockInteraction.Setup(i => i.GetLogoutContextAsync(id!, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LogoutRequest(null!, trusted ? new LogoutMessage { ClientId = "client" } : null));
        var page = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = context }
        };

        Assert.IsType<PageResult>(await page.OnGetAsync(id));
        Assert.Equal(authenticated && !trusted, page.ShowLogoutPrompt);
        var times = trusted ? Times.Once() : Times.Never();
        mockSignInManager.Verify(s => s.SignOutAsync(), times);
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<UserLogoutSuccessEvent>(), It.IsAny<CancellationToken>()), times);
        mockInteraction.Verify(
            i => i.GetLogoutContextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            hasContext ? Times.Once() : Times.Never());
    }

    [Fact]
    public async Task Should_LookupLogoutContextOnceAndRenderIFrame_When_TrustedOnGetHasPostLogoutRedirectAndIFrameUrl()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        const string logoutId = "logout-trusted-iframe";
        const string expectedIFrameUrl = "https://client.local/signout-oidc";
        const string expectedRedirectUri = "https://client.local/after";

        var context = new DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new("sub", "user-1"), new("name", "Alice")], "test"))
        };

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest(
                expectedIFrameUrl,
                new LogoutMessage { ClientId = "client", PostLogoutRedirectUri = expectedRedirectUri }));

        var page = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = context }
        };

        IActionResult result = await page.OnGetAsync(logoutId);

        Assert.IsType<PageResult>(result);
        Assert.Equal(expectedIFrameUrl, page.SignOutIFrameUrl);
        Assert.Equal(expectedRedirectUri, page.PostLogoutRedirectUri);
        Assert.False(page.ShowLogoutPrompt);
        mockInteraction.Verify(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()), Times.Once());
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Once());
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<UserLogoutSuccessEvent>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task Should_LookupLogoutContextOnceAndRedirect_When_TrustedOnGetHasPostLogoutRedirectWithoutIFrame()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        const string logoutId = "logout-trusted-redirect";
        const string expectedRedirectUri = "https://client.local/after";

        var context = new DefaultHttpContext
        {
            User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [new("sub", "user-1"), new("name", "Alice")], "test"))
        };

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest(
                (string?)null!,
                new LogoutMessage { ClientId = "client", PostLogoutRedirectUri = expectedRedirectUri }));

        var page = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = context }
        };

        IActionResult result = await page.OnGetAsync(logoutId);

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal(expectedRedirectUri, redirect.Url);
        Assert.Equal(expectedRedirectUri, page.PostLogoutRedirectUri);
        mockInteraction.Verify(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()), Times.Once());
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Once());
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<UserLogoutSuccessEvent>(), It.IsAny<CancellationToken>()), Times.Once());
    }

    [Fact]
    public async Task Should_SkipSignOutAndStillRedirect_When_UnauthenticatedUserTriggersTrustedOnGet()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        const string logoutId = "logout-unauth-trusted";
        const string expectedRedirectUri = "https://client.local/after";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest(
                (string?)null!,
                new LogoutMessage { ClientId = "client", PostLogoutRedirectUri = expectedRedirectUri }));

        var page = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await page.OnGetAsync(logoutId);

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal(expectedRedirectUri, redirect.Url);
        mockInteraction.Verify(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()), Times.Once());
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Never());
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<UserLogoutSuccessEvent>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Should_NotLookupLogoutContext_When_LogoutIdIsNullOrEmpty(string? logoutId)
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        var page = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<PageResult>(await page.OnGetAsync(logoutId));
        Assert.IsType<PageResult>(await page.OnPostAsync());
        mockInteraction.Verify(i => i.GetLogoutContextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never());
    }
}
