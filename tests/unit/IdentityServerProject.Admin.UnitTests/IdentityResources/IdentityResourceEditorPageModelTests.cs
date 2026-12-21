using IdentityServerProject.Pages.Admin;
using IdentityServerProject.Pages.Admin.IdentityResources;
using IdentityServerProject.Pages.Shared;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.IdentityResources;

public class IdentityResourceEditorPageModelTests
{
    private static IdentityResourceEditorModel Editor() => new()
    {
        Name = "profile",
        DisplayName = "Profile",
        Description = "Profile data",
        Enabled = true,
        Required = false,
        Emphasize = true,
        ShowInDiscoveryDocument = true,
        UserClaims = new List<string> { "name" }
    };

    [Fact]
    public async Task Should_ReloadEditorWithoutUpdating_When_OnPostSaveInvalidModelState()
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("profile"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Editor());
        var model = new EditModel(service.Object) { Name = "profile" };
        model.ModelState.AddModelError("Input.DisplayName", "Too long");

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Profile", model.Editor.DisplayName);
        Assert.Null(model.Input.DisplayName);
        service.Verify(s => s.UpdateBasicsAsync(It.IsAny<UpdateIdentityResourceBasicsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_ReloadEditorAndShowServiceReason_When_OnPostRemoveClaimWithProtectedResource()
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s =>
                s.RemoveClaimAsync(ScopeName.Create("openid"), ClaimType.Create("sub"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityResourceEditResult.Protected("The openid resource must retain the sub claim."));
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("openid"), It.IsAny<CancellationToken>())).ReturnsAsync(
            new IdentityResourceEditorModel
            {
                Name = "openid",
                DisplayName = "OpenID",
                Enabled = true,
                ShowInDiscoveryDocument = true,
                UserClaims = new List<string> { "sub" }
            });
        var model = new EditModel(service.Object);

        IActionResult result = await model.OnPostRemoveClaimAsync("openid", "sub", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("OpenID", model.Input.DisplayName);
        Assert.Equal("The openid resource must retain the sub claim.",
            model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    // ---------- Claim chip locking (B-004) ----------
    //
    // These are the point of moving the projection off the view: the rule deciding which claims a
    // resource may not lose is now reachable without rendering a page. The same three rules are
    // enforced by IdentityResourceEditorService.RemoveClaimCoreAsync, which is what actually
    // refuses — a locked chip is an affordance, not the guard.

    private static async Task<EditModel> ModelForAsync(IdentityResourceEditorModel editor)
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create(editor.Name), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        var model = new EditModel(service.Object) { Name = editor.Name };
        await model.OnGetAsync(CancellationToken.None);
        return model;
    }

    [Fact]
    public async Task Should_BeRemovable_When_ClaimChipsWithOrdinaryClaimOnUnprotectedResource()
    {
        ScopeChipItem chip = Assert.Single((await ModelForAsync(Editor())).ClaimChips);

        Assert.Equal("name", chip.Text);
        Assert.False(chip.IsLocked);
    }

    [Fact]
    public async Task Should_BeLockedWithThePolicysOwnMessage_When_ClaimChipsInvariantClaim()
    {
        IdentityResourceEditorModel editor = Editor();
        editor.Name = "openid";
        editor.UserClaims = new List<string> { "sub" };

        ScopeChipItem chip = Assert.Single((await ModelForAsync(editor)).ClaimChips);

        Assert.True(chip.IsLocked);
        Assert.Equal(BuiltInIdentityResourcePolicy.InvariantClaimMessage("openid", "sub"), chip.LockReason);
    }

    [Fact]
    public async Task Should_LockEveryClaim_When_ClaimChipsWithProtectedResource()
    {
        IdentityResourceEditorModel editor = Editor();
        editor.IsProtected = true;
        editor.UserClaims = new List<string> { "name", "email" };

        Assert.All((await ModelForAsync(editor)).ClaimChips, chip => Assert.True(chip.IsLocked));
    }

    [Fact]
    public async Task Should_PreferInvariantClaimReasonOverGeneralProtection_When_RenderingClaimChips()
    {
        // Ordering matters: "openid needs sub" is more useful than "this resource is protected",
        // and the service reports them in the same order.
        IdentityResourceEditorModel editor = Editor();
        editor.Name = "openid";
        editor.IsProtected = true;
        editor.UserClaims = new List<string> { "sub" };

        ScopeChipItem chip = Assert.Single((await ModelForAsync(editor)).ClaimChips);

        Assert.Contains("required by", chip.LockReason);
        Assert.DoesNotContain("cannot be modified", chip.LockReason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnPageWithModelStateError_When_OnPostAddClaimWithEmptyClaimType(string? claimType)
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("profile"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Editor());

        var model = new EditModel(service.Object)
        {
            Name = "profile",
            Claim = new ClaimInputModel { ClaimType = claimType }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Equal("Profile", model.Editor.DisplayName);
        Assert.Equal("Profile", model.Input.DisplayName);
        Assert.True(model.ModelState.ContainsKey("Claim.ClaimType"));
        Assert.NotEmpty(model.ModelState["Claim.ClaimType"]!.Errors);
        service.Verify(
            s => s.AddClaimAsync(It.IsAny<ScopeName>(), It.IsAny<ClaimType>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_ReturnPageWithModelStateError_When_OnPostAddClaimTooLongClaimType()
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("profile"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Editor());

        var model = new EditModel(service.Object)
        {
            Name = "profile",
            Claim = new ClaimInputModel { ClaimType = new string('c', ValidationConstants.MaxClaimTypeLength + 1) }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.True(model.ModelState.ContainsKey("Claim.ClaimType"));
        Assert.NotEmpty(model.ModelState["Claim.ClaimType"]!.Errors);
        service.Verify(
            s => s.AddClaimAsync(It.IsAny<ScopeName>(), It.IsAny<ClaimType>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_CallServiceAndRedirect_When_OnPostAddClaimWithValidClaimType()
    {
        var service = new Mock<IIdentityResourceEditorService>();
        service.Setup(s => s.AddClaimAsync(ScopeName.Create("profile"), ClaimType.Create("email"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityResourceEditResult.Succeeded);

        var model = new EditModel(service.Object)
        {
            Name = "profile",
            Claim = new ClaimInputModel { ClaimType = "email" }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("profile", redirect.RouteValues!["name"]);
    }

    [Theory]
    [InlineData(IdentityResourceEditOutcome.Success)]
    [InlineData(IdentityResourceEditOutcome.Protected)]
    [InlineData(IdentityResourceEditOutcome.NotFound)]
    public async Task Should_HandleEditorOutcome_When_SaveBasics(IdentityResourceEditOutcome outcome)
    {
        var service = new Mock<IIdentityResourceEditorService>();
        var editor = Editor();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("profile"), It.IsAny<CancellationToken>())).ReturnsAsync(editor);
        service.Setup(s => s.UpdateBasicsAsync(It.Is<UpdateIdentityResourceBasicsCommand>(c => c.Name == ScopeName.Create("profile")),
            It.IsAny<CancellationToken>())).ReturnsAsync(outcome switch
            {
                IdentityResourceEditOutcome.Success => IdentityResourceEditResult.Succeeded,
                IdentityResourceEditOutcome.Protected => IdentityResourceEditResult.Protected("Protected"),
                _ => IdentityResourceEditResult.NotFound
            });
        var page = new EditModel(service.Object) { Name = "profile" };
        var result = await page.OnPostSaveAsync(default);
        if (outcome == IdentityResourceEditOutcome.Success)
            Assert.Equal("profile", Assert.IsType<RedirectToPageResult>(result).RouteValues!["name"]);
        else if (outcome == IdentityResourceEditOutcome.NotFound)
            Assert.IsType<NotFoundResult>(result);
        else
        {
            Assert.IsType<PageResult>(result);
            Assert.Same(editor, page.Editor);
            Assert.Equal("Profile", page.Input.DisplayName);
            Assert.Equal("Protected", Assert.Single(page.ModelState[""]!.Errors).ErrorMessage);
        }
    }

    [Fact]
    public async Task Should_BeLockedEvenOnCustomResources_When_OpenIdScope()
    {
        var editor = Editor();
        editor.UserClaims.Clear();
        editor.UserClaims.Add("openid");
        var chip = Assert.Single((await ModelForAsync(editor)).ClaimChips);
        Assert.True(chip.IsLocked);
        Assert.Equal("openid", chip.Text);
    }
}
