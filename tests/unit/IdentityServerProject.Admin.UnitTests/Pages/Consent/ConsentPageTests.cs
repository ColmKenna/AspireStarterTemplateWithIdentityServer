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
    private readonly AuthorizationRequest _request;
    private readonly IndexModel _page;

    public ConsentPageTests()
    {
        _request = new AuthorizationRequest
        {
            Client = new Client { ClientId = "sales" },
            ValidatedResources = new ResourceValidationResult(new Resources
            {
                ApiScopes = [new ApiScope("order", "One order") { Description = "Read it", Emphasize = true }],
                IdentityResources = [new Duende.IdentityServer.Models.IdentityResources.OpenId()],
                OfflineAccess = true
            }, [new ParsedScopeValue("openid"), new ParsedScopeValue("order:7", "order", "7"), new ParsedScopeValue("offline_access")])
        };
        _interaction.Setup(i => i.GetAuthorizationContextAsync(ReturnUrl, It.IsAny<CancellationToken>())).ReturnsAsync(_request);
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
        var result = post ? await _page.OnPostAsync("", true, []) : await _page.OnGetAsync("");
        Assert.Equal("/Error", Assert.IsType<RedirectToPageResult>(result).PageName);
        _interaction.Verify(i => i.GrantConsentAsync(It.IsAny<AuthorizationRequest>(), It.IsAny<ConsentResponse>(),
            It.IsAny<CancellationToken>()), Times.Never);
        _events.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Should_ListEveryRequestedScopeWithClientIdFallback_When_Get()
    {
        Assert.IsType<PageResult>(await _page.OnGetAsync(ReturnUrl));
        Assert.Equal(ReturnUrl, _page.ReturnUrl);
        Assert.Equal("sales", _page.ClientName);
        Assert.Equal(
            [
                new RequestedPermission("openid", "Your user identifier", null, IsRequired: true, IsEmphasized: false, IsSelected: true),
                new RequestedPermission("order:7", "One order", "Read it", IsRequired: false, IsEmphasized: true, IsSelected: true),
                new RequestedPermission("offline_access", "Stay signed in", "It keeps its access while you are not using it.",
                    IsRequired: false, IsEmphasized: false, IsSelected: true)
            ],
            _page.Permissions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_GrantRequiredAndSelectedScopesAndRaiseMatchingEvent_When_Post(bool allow)
    {
        // "invoices" was not requested, so selecting it must not grant it.
        var result = await _page.OnPostAsync(ReturnUrl, allow, ["order:7", "invoices"]);
        Assert.Equal(ReturnUrl, Assert.IsType<RedirectResult>(result).Url);
        var grant = Assert.Single(_interaction.Invocations, i => i.Method.Name == "GrantConsentAsync");
        var consent = Assert.IsType<ConsentResponse>(grant.Arguments[1]);
        var raised = Assert.Single(_events.Invocations).Arguments[0];
        if (allow)
        {
            Assert.True(consent.RememberConsent);
            Assert.Equal(["openid", "order:7"], consent.ScopesValuesConsented);
            Assert.Equal(["openid", "order:7"], Assert.IsType<ConsentGrantedEvent>(raised).GrantedScopes);
        }
        else
        {
            Assert.Equal(InteractionError.AccessDenied, consent.Error);
            Assert.IsType<ConsentDeniedEvent>(raised);
        }
    }

    [Fact]
    public async Task Should_AskAgain_When_AllowedWithNothingSelected()
    {
        _request.ValidatedResources = new ResourceValidationResult(
            new Resources { ApiScopes = [new ApiScope("orders", "Orders")] }, [new ParsedScopeValue("orders")]);

        Assert.IsType<PageResult>(await _page.OnPostAsync(ReturnUrl, true, []));

        Assert.NotNull(_page.ErrorMessage);
        Assert.False(Assert.Single(_page.Permissions).IsSelected);
        Assert.DoesNotContain(_interaction.Invocations, i => i.Method.Name == "GrantConsentAsync");
        _events.VerifyNoOtherCalls();
    }
}
