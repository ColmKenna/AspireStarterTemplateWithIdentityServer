using IdentityServerProject.Pages.Admin.Apis;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Apis;

/// <summary>
///     Unit tests for <see cref="EditorModel" /> handler logic, exercised directly against a
///     mocked <see cref="IApiResourceEditorService" /> (no HTTP pipeline involved).
/// </summary>
public class ApiResourceEditorPageModelTests
{
    private static ApiResourceEditorModel MakeEditor(string name = "sales.api", bool isNew = false) => new()
    {
        IsNew = isNew,
        Name = name,
        DisplayName = "Sales API",
        Description = "Desc",
        Enabled = true,
        Secrets = new List<ApiResourceSecretItem>(),
        Scopes = new List<string>(),
        Claims = new List<string>()
    };

    private static EditorModel CreateModel(
        IApiResourceEditorService apiResourceEditorService,
        ISecretRevealService? secretRevealService = null) =>
        new(apiResourceEditorService, secretRevealService ?? Mock.Of<ISecretRevealService>());

    // ---------- OnGetAsync ----------

    [Fact]
    public async Task Should_ReturnEmptyCreateModeEditorOnBasicsTab_When_OnGetWithNoName()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock.Object);
        model.Name = null;
        model.Tab = "secrets";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.True(model.Editor.IsNew);
        Assert.Equal("basics", model.Tab);
        mock.Verify(s => s.GetForEditAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_PopulateEditor_When_OnGetWithNameResolvesToResource()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("Sales API", model.Basics.DisplayName);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnGetWithNameDoesNotResolve()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(default(ApiResourceEditorModel));

        EditorModel model = CreateModel(mock.Object);
        model.Name = "missing";

        IActionResult result = await model.OnGetAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData("secrets", "secrets")]
    [InlineData("SCOPES", "scopes")]
    [InlineData("claims", "claims")]
    [InlineData("bogus", "basics")]
    [InlineData(null, "basics")]
    public async Task Should_NormalizeToKnownTab_When_OnGetWithTabQueryString(string? requestedTab, string expectedTab)
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Tab = requestedTab!;

        await model.OnGetAsync(CancellationToken.None);

        Assert.Equal(expectedTab, model.Tab);
    }

    // ---------- OnPostSaveBasicsAsync ----------

    [Fact]
    public async Task Should_RedirectToEditorWithSavedNameAndBasicsTab_When_OnPostSaveBasicsWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.SucceededResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = null;
        model.Basics = new EditorModel.BasicsInputModel { Name = "new.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("new.api", redirect.RouteValues!["name"]);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task Should_SetErrorAndRedisplayPage_When_OnPostSaveBasicsWithNameCollision()
    {
        ApiResourceEditorModel editor = MakeEditor("original.api");
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("original.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ConflictResult("Basics.Name",
                "An API resource named 'taken.api' already exists."));

        EditorModel model = CreateModel(mock.Object);
        model.Name = "original.api";
        model.Basics = new EditorModel.BasicsInputModel { Name = "taken.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("Basics.Name"));
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostSaveBasicsWithOriginalResourceNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.NotFoundResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "gone.api";
        model.Basics = new EditorModel.BasicsInputModel { Name = "gone.api" };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostAddSecretAsync ----------

    [Fact]
    public async Task Should_StoreOnlyOpaqueHandleAndRedirectToSecretsTab_When_OnPostAddSecretWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddSecretAsync(It.IsAny<AddApiResourceSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResourceAddSecretResult.Succeeded("the-plaintext-secret"));

        var reveals = new Mock<ISecretRevealService>();
        reveals.Setup(service => service.IssueAsync(
                new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"),
                "the-plaintext-secret",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SecretRevealTicket(SecretRevealHandle.Create("opaque-handle"),
                DateTimeOffset.UtcNow.AddMinutes(5)));

        EditorModel model = CreateModel(mock.Object, reveals.Object);
        model.Name = "sales.api";
        model.Secret = new EditorModel.SecretInputModel { Description = "desc" };

        IActionResult result = await model.OnPostAddSecretAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("secrets", redirect.RouteValues!["tab"]);
        Assert.Null(model.GeneratedSecret);
        Assert.Equal("opaque-handle", model.SecretRevealHandle);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostAddSecretWithResourceNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddSecretAsync(It.IsAny<AddApiResourceSecretCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(ApiResourceAddSecretResult.NotFound);

        EditorModel model = CreateModel(mock.Object);
        model.Name = "missing";

        IActionResult result = await model.OnPostAddSecretAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostDeleteAsync ----------

    [Fact]
    public async Task Should_RedirectToIndexPage_When_OnPostDeleteWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DeleteAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDeleteAsync("DELETE", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("./Index", redirect.PageName);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostDeleteWithResourceNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DeleteAsync(ScopeName.Create("missing"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "missing";

        IActionResult result = await model.OnPostDeleteAsync("DELETE", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- OnPostEnableAsync / OnPostDisableAsync ----------

    [Fact]
    public async Task Should_RedirectToBasicsTab_When_OnPostDisableWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDisableAsync("DISABLE", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task Should_RedirectWithoutDeleting_When_OnPostDeleteInvalidConfirmation()
    {
        var mock = new Mock<IApiResourceEditorService>();
        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDeleteAsync("delete", CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Contains("Type DELETE", model.ErrorMessage);
        mock.Verify(s => s.DeleteAsync(It.IsAny<ScopeName>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostEnableWithResourceNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("missing"), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "missing";

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    // ---------- Scope & claim handlers ----------

    [Fact]
    public async Task Should_RedirectToScopesTab_When_OnPostAttachScopeWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AttachScopeAsync(ScopeName.Create("sales.api"), ScopeName.Create("sales.read"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.AttachScope = new EditorModel.AttachScopeInputModel { ScopeName = "sales.read" };

        IActionResult result = await model.OnPostAttachScopeAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("scopes", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostDetachScopeWithScopeNotAttached()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.DetachScopeAsync(ScopeName.Create("sales.api"), ScopeName.Create("sales.read"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostDetachScopeAsync("sales.read", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Should_RedirectToClaimsTab_When_OnPostAddClaimWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddClaimAsync(It.IsAny<AddApiResourceClaimCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Claim = new EditorModel.ClaimInputModel { ClaimType = "department" };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("claims", redirect.RouteValues!["tab"]);
    }

    [Fact]
    public async Task Should_ReloadEditorAndRedisplayClaimsTab_When_OnPostRemoveClaimWithValidationFailure()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s =>
                s.RemoveClaimAsync(ScopeName.Create("sales.api"), ClaimType.Create("sub"),
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure("Claim.ClaimType", "The sub claim cannot be removed."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Tab = "basics";

        IActionResult result = await model.OnPostRemoveClaimAsync("sub", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("claims", model.Tab);
        Assert.Equal("The sub claim cannot be removed.",
            model.ModelState["Claim.ClaimType"]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public async Task Should_ReloadEditorAndRedisplaySecretsTab_When_OnPostRevokeSecretWithValidationFailure()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.RevokeSecretAsync(ScopeName.Create("sales.api"), 17, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure(string.Empty, "The secret cannot be revoked."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostRevokeSecretAsync(17, "REVOKE", CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("secrets", model.Tab);
        Assert.Equal("The secret cannot be revoked.", model.ModelState[string.Empty]!.Errors.Single().ErrorMessage);
    }

    [Fact]
    public async Task Should_RedisplayBasicsWithoutSaving_When_OnPostSaveBasicsInvalidModelState()
    {
        var editor = MakeEditor();
        var service = new Mock<IApiResourceEditorService>();
        service.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        EditorModel model = CreateModel(service.Object);
        model.Name = "sales.api";
        model.Tab = "secrets";
        model.ModelState.AddModelError("Basics.Name", "Invalid name");

        Assert.IsType<PageResult>(await model.OnPostSaveBasicsAsync());
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.Equal("Invalid name", Assert.Single(model.ModelState["Basics.Name"]!.Errors).ErrorMessage);
        service.Verify(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_ReloadBasicsWithError_When_OnPostSaveBasicsWithServiceValidationFailure()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ValidationFailure("Basics.Name", "The Name field is required."));

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Tab = "secrets";
        model.Basics = new EditorModel.BasicsInputModel { Name = string.Empty };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("basics", model.Tab);
        Assert.Equal("The Name field is required.", Assert.Single(model.ModelState["Basics.Name"]!.Errors).ErrorMessage);
    }

    [Fact]
    public async Task Should_AddFieldErrorsToModelState_When_OnPostSaveBasicsWithStronglyTypedValidationErrors()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var validationErrors = new ApiResourceBasicsValidationErrors();
        validationErrors.AddNameError("Name is required.");
        validationErrors.AddDisplayNameError("Display name is invalid.");
        validationErrors.AddDescriptionError("Description is too long.");

        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.SaveBasicsAsync(It.IsAny<SaveApiResourceBasicsCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SaveApiResourceBasicsResult.ValidationFailure(validationErrors));

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Basics = new EditorModel.BasicsInputModel { Name = string.Empty };

        IActionResult result = await model.OnPostSaveBasicsAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("Basics.Name"));
        Assert.True(model.ModelState.ContainsKey("Basics.DisplayName"));
        Assert.True(model.ModelState.ContainsKey("Basics.Description"));
    }

    // ---------- OnPostCreateScopeAsync ----------

    [Fact]
    public async Task Should_SetErrorAndRedisplayPage_When_OnPostCreateScopeWithNameCollision()
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());
        mock.Setup(s => s.CreateScopeAsync(It.IsAny<CreateApiResourceScopeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ConflictResult("CreateScope.ScopeName",
                "A scope named 'taken.scope' already exists."));

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.CreateScope = new EditorModel.CreateScopeInputModel { ScopeName = "taken.scope" };

        IActionResult result = await model.OnPostCreateScopeAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.False(model.ModelState.IsValid);
        Assert.True(model.ModelState.ContainsKey("CreateScope.ScopeName"));
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_OnPostCreateScopeWithResourceNotFound()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.CreateScopeAsync(It.IsAny<CreateApiResourceScopeCommand>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "missing";
        model.CreateScope = new EditorModel.CreateScopeInputModel { ScopeName = "new.scope" };

        IActionResult result = await model.OnPostCreateScopeAsync(CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("revoke")]
    [InlineData("enable")]
    [InlineData("disable")]
    [InlineData("delete")]
    public async Task Should_RejectMissingNameBeforeCallingService_When_ExistingResourceActions(string action)
    {
        var service = new Mock<IApiResourceEditorService>(MockBehavior.Strict);
        EditorModel model = CreateModel(service.Object);
        var result = action switch
        {
            "add" => await model.OnPostAddSecretAsync(),
            "revoke" => await model.OnPostRevokeSecretAsync(1, "REVOKE"),
            "enable" => await model.OnPostEnableAsync(),
            "disable" => await model.OnPostDisableAsync("DISABLE"),
            "delete" => await model.OnPostDeleteAsync("DELETE"),
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
        Assert.IsType<NotFoundResult>(result);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("revoke", "REVOKE", "secrets")]
    [InlineData("disable", "DISABLE", "basics")]
    public async Task Should_RejectIncorrectConfirmation_When_DestructiveActions(string action, string expected, string tab)
    {
        var service = new Mock<IApiResourceEditorService>(MockBehavior.Strict);
        EditorModel model = CreateModel(service.Object);
        model.Name = "sales.api";
        var result = action == "disable" ? await model.OnPostDisableAsync(action)
            : await model.OnPostRevokeSecretAsync(1, action);
        Assert.Equal(tab, Assert.IsType<RedirectToPageResult>(result).RouteValues!["tab"]);
        Assert.Contains(expected, model.ErrorMessage);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_ReturnNotFound_When_ToggleWithMissingResource(bool enable)
    {
        var service = new Mock<IApiResourceEditorService>(MockBehavior.Strict);
        service.Setup(s => s.SetEnabledAsync(ScopeName.Create("removed"), enable, default))
            .ReturnsAsync(AdminMutationResult.NotFoundResult());
        EditorModel model = CreateModel(service.Object);
        model.Name = "removed";
        var result = enable ? await model.OnPostEnableAsync() : await model.OnPostDisableAsync("DISABLE");
        Assert.IsType<NotFoundResult>(result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_RedirectToSecretsOnlyOnSuccess_When_RevokingSecret(bool exists)
    {
        var service = new Mock<IApiResourceEditorService>(MockBehavior.Strict);
        service.Setup(s => s.RevokeSecretAsync(ScopeName.Create("sales.api"), 42, default))
            .ReturnsAsync(exists ? AdminMutationResult.Success() : AdminMutationResult.NotFoundResult());
        EditorModel model = CreateModel(service.Object);
        model.Name = "sales.api";
        var result = await model.OnPostRevokeSecretAsync(42, "REVOKE");
        if (exists) Assert.Equal("secrets", Assert.IsType<RedirectToPageResult>(result).RouteValues!["tab"]);
        else Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task Should_RedirectToBasicsTab_When_OnPostEnableWithSuccess()
    {
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.SetEnabledAsync(ScopeName.Create("sales.api"), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.Success());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";

        IActionResult result = await model.OnPostEnableAsync(CancellationToken.None);

        RedirectToPageResult redirect = Assert.IsType<RedirectToPageResult>(result);
        Assert.Equal("sales.api", redirect.RouteValues!["name"]);
        Assert.Equal("basics", redirect.RouteValues!["tab"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task Should_PassEmptyClaimTypeAndRedisplayClaimsTab_When_OnPostAddClaimWithNullOrWhitespace(
        string? claimType)
    {
        ApiResourceEditorModel editor = MakeEditor();
        var mock = new Mock<IApiResourceEditorService>();
        mock.Setup(s => s.AddClaimAsync(
                new AddApiResourceClaimCommand(ScopeName.Create("sales.api"), ClaimType.Empty),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminMutationResult.ValidationFailure("Claim.ClaimType", "Claim type is required."));
        mock.Setup(s => s.GetForEditAsync(ScopeName.Create("sales.api"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(editor);
        mock.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<string>());

        EditorModel model = CreateModel(mock.Object);
        model.Name = "sales.api";
        model.Claim = new EditorModel.ClaimInputModel { ClaimType = claimType! };

        IActionResult result = await model.OnPostAddClaimAsync(CancellationToken.None);

        Assert.IsType<PageResult>(result);
        Assert.Same(editor, model.Editor);
        Assert.Equal("claims", model.Tab);
        Assert.Equal("Claim type is required.",
            Assert.Single(model.ModelState["Claim.ClaimType"]!.Errors).ErrorMessage);
    }
}
