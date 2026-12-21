using System.Security.Claims;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Pages.Consent;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Pages.Consent;

public sealed class ConsentPageTests
{
    private const string ReturnUrl = "/connect/authorize/callback";
    private readonly Mock<IIdentityServerInteractionService> _interaction = new();
    private readonly Mock<IEventService> _events = new();
    private readonly IndexModel _page;

    public ConsentPageTests()
    {
        var request = new AuthorizationRequest
        {
            Client = new Client { ClientId = "sales" },
            ValidatedResources = new ResourceValidationResult(new Resources
            {
                ApiScopes = [new ApiScope("orders", "Orders")],
                IdentityResources = [new Duende.IdentityServer.Models.IdentityResources.OpenId()]
            }, [new ParsedScopeValue("orders")])
        };
        _interaction.Setup(i => i.GetAuthorizationContextAsync(ReturnUrl, It.IsAny<CancellationToken>())).ReturnsAsync(request);
        _page = new IndexModel(_interaction.Object, _events.Object)
        {
            PageContext = new PageContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "alice")], "test")) }
            }
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_RedirectToErrorWithoutGrantingConsent_When_MissingContext(bool post)
    {
        var result = post ? await _page.OnPostAsync("", true) : await _page.OnGetAsync("");
        Assert.Equal("/Error", Assert.IsType<RedirectToPageResult>(result).PageName);
        _interaction.Verify(i => i.GrantConsentAsync(It.IsAny<AuthorizationRequest>(), It.IsAny<ConsentResponse>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _events.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_DisplayApiAndIdentityScopesWithClientIdFallback_When_Get()
    {
        Assert.IsType<PageResult>(await _page.OnGetAsync(ReturnUrl));
        Assert.Equal(ReturnUrl, _page.ReturnUrl);
        Assert.Equal("sales", _page.ClientName);
        Assert.Equal(["orders", "openid"], _page.ScopesRequested.Select(s => s.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_UseOnlyParsedScopesAndRaiseMatchingEvent_When_Post(bool allow)
    {
        var result = await _page.OnPostAsync(ReturnUrl, allow);
        Assert.Equal(ReturnUrl, Assert.IsType<RedirectResult>(result).Url);
        var grant = Assert.Single(_interaction.Invocations, i => i.Method.Name == "GrantConsentAsync");
        var consent = Assert.IsType<ConsentResponse>(grant.Arguments[1]);
        var raised = Assert.Single(_events.Invocations).Arguments[0];
        if (allow)
        {
            Assert.True(consent.RememberConsent);
            Assert.Equal(["orders"], consent.ScopesValuesConsented);
            Assert.IsType<ConsentGrantedEvent>(raised);
        }
        else
        {
            Assert.Equal(InteractionError.AccessDenied, consent.Error);
            Assert.IsType<ConsentDeniedEvent>(raised);
        }
    }
}
