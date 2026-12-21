using IdentityServerProject.Pages.Admin;
using IdentityServerProject.Pages.Admin.ApiScopes;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.ApiScopes;

/// <summary>
///     Unit tests for <see cref="EditModel" /> handler logic, exercised directly against a
///     mocked <see cref="IApiScopeEditorService" /> (no HTTP pipeline involved).
/// </summary>
public class ApiScopeEditorPageModelTests
{
    private static ApiScopeEditorModel MakeEditor(string name = "sales.scope") => new()
    {
        Name = name,
        DisplayName = "Sales Scope",
        Description = "Desc",
        Claims = new List<string>()
    };

    // ---------- OnGetAsync ----------

    [Fact]
    public async Task Should_PopulateEditorAndInput_When_OnGetWithNameResolvesToScope()
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object) { Name = "sales.scope" };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("Sales Scope", model.Input.DisplayName);
        Assert.Equal("Desc", model.Input.Description);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnGetWithNameDoesNotResolve()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(default(ApiScopeEditorModel));

        var model = new EditModel(mock.Object) { Name = "missing" };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnGetWithNoName()
    {
        var mock = new Mock<IApiScopeEditorService>();

        var model = new EditModel(mock.Object) { Name = string.Empty };

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        mock.Verify(s => s.GetForEditAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- OnPostSaveAsync ----------

    [Fact]
    public async Task Should_UpdateBasicsAndRedirectToSameScope_When_OnPostSaveWithValid()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.UpdateBasicsAsync(
                new UpdateApiScopeBasicsCommand(
                    ScopeName.Create("sales.scope"), "New Display", "New Desc", true, false, false, true),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Input = new ResourceEditInputModel { DisplayName = "New Display", Description = "New Desc" }
        };

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
        mock.Verify(s => s.UpdateBasicsAsync(
            new UpdateApiScopeBasicsCommand(
                ScopeName.Create("sales.scope"), "New Display", "New Desc", true, false, false, true),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostSaveWhenServiceReportsNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s =>
                s.UpdateBasicsAsync(It.Is<UpdateApiScopeBasicsCommand>(c => c.Name == ScopeName.Create("gone.scope")),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(false).Verifiable();

        var model = new EditModel(mock.Object) { Name = "gone.scope", Input = new ResourceEditInputModel() };

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
        mock.Verify();
    }

    [Fact]
    public async Task Should_RedisplayPageWithoutCallingService_When_OnPostSaveInvalidModelState()
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Input = new ResourceEditInputModel { DisplayName = new string('x', 500) }
        };
        model.ModelState.AddModelError("Input.DisplayName", "Too long");

        IActionResult result = await model.OnPostSaveAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        mock.Verify(
            s => s.UpdateBasicsAsync(It.IsAny<UpdateApiScopeBasicsCommand>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------- OnPostAddClaimAsync ----------

    [Fact]
    public async Task Should_RedirectToSameScope_When_OnPostAddClaimWithSuccess()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.AddClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("email"),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Claim = new ClaimInputModel { ClaimType = "email" }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostAddClaimWithScopeNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s =>
                s.AddClaimAsync(ScopeName.Create("missing"), ClaimType.Create("email"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var model = new EditModel(mock.Object)
        {
            Name = "missing",
            Claim = new ClaimInputModel { ClaimType = "email" }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_ReturnPageWithModelStateError_When_OnPostAddClaimWithEmptyClaimType(string? claimType)
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Claim = new ClaimInputModel { ClaimType = claimType }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("Sales Scope", model.Input.DisplayName);
        Assert.True(model.ModelState.ContainsKey("Claim.ClaimType"));
        Assert.NotEmpty(model.ModelState["Claim.ClaimType"]!.Errors);
        mock.Verify(
            s => s.AddClaimAsync(It.IsAny<ScopeName>(), It.IsAny<ClaimType>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_ReturnPageWithModelStateError_When_OnPostAddClaimTooLongClaimType()
    {
        ApiScopeEditorModel editor = MakeEditor();
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.scope"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        var model = new EditModel(mock.Object)
        {
            Name = "sales.scope",
            Claim = new ClaimInputModel { ClaimType = new string('c', ValidationConstants.MaxClaimTypeLength + 1) }
        };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.True(model.ModelState.ContainsKey("Claim.ClaimType"));
        Assert.NotEmpty(model.ModelState["Claim.ClaimType"]!.Errors);
        mock.Verify(
            s => s.AddClaimAsync(It.IsAny<ScopeName>(), It.IsAny<ClaimType>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // ---------- OnPostRemoveClaimAsync ----------

    [Fact]
    public async Task Should_RedirectToSameScope_When_OnPostRemoveClaimWithSuccess()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.RemoveClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("email"),
            It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var model = new EditModel(mock.Object);

        IActionResult result = await model.OnPostRemoveClaimAsync("sales.scope", "email", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.scope", redirect.RouteValues!["name"]);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostRemoveClaimWithScopeOrClaimNotFound()
    {
        var mock = new Mock<IApiScopeEditorService>();
        mock.Setup(s => s.RemoveClaimAsync(ScopeName.Create("sales.scope"), ClaimType.Create("missing-claim"),
            It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var model = new EditModel(mock.Object);

        IActionResult result =
            await model.OnPostRemoveClaimAsync("sales.scope", "missing-claim", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }
}