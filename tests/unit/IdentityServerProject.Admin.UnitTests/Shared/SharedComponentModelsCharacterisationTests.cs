using System.Text.Encodings.Web;
using IdentityServerProject.Pages.Shared;
using Microsoft.AspNetCore.Html;

namespace IdentityServerProject.Admin.UnitTests.Shared;

/// <summary>
///     Locks in the construction defaults and rendering rules of the shared partial-view models
///     before they are refactored. These tests describe current behaviour.
/// </summary>
public class SharedComponentModelsCharacterisationTests
{
    [Fact]
    public void SafeMarkupBody_WithNoArgs_ReturnsMarkupVerbatimIncludingBraces()
    {
        IHtmlContent content = SafeMarkupBody.Render("<strong>{literal}</strong>", [], HtmlEncoder.Default);

        Assert.Equal("<strong>{literal}</strong>", content.ToString());
    }

    [Fact]
    public void SafeMarkupBody_WithArgs_EncodesEachArgumentButNotTheMarkup()
    {
        IHtmlContent content = SafeMarkupBody.Render(
            "<strong>{0}</strong> and <em>{1}</em>",
            ["<script>", "a&b"],
            HtmlEncoder.Default);

        Assert.Equal("<strong>&lt;script&gt;</strong> and <em>a&amp;b</em>", content.ToString());
    }

    [Fact]
    public void SafeMarkupBody_WithNullArg_SubstitutesEmptyString()
    {
        IHtmlContent content = SafeMarkupBody.Render("[{0}]", [null!], HtmlEncoder.Default);

        Assert.Equal("[]", content.ToString());
    }

    [Fact]
    public void ConfirmationModalModel_WithOnlyRequiredArguments_UsesDefaults()
    {
        var model = new ConfirmationModalModel("dialog", "Delete", "Delete", "Body");

        Assert.Equal("dialog", model.DialogId);
        Assert.Equal("Delete", model.Title);
        Assert.Equal("Delete", model.Handler);
        Assert.Equal("Body", model.BodyHtml);
        Assert.Null(model.ConfirmWord);
        Assert.Equal("Confirm", model.SubmitText);
        Assert.Equal("btn-danger", model.SubmitClass);
        Assert.Null(model.SubmitId);
        Assert.Null(model.RouteName);
        Assert.Null(model.BodyId);
        Assert.Empty(model.BodyArgs);
        Assert.Null(model.BodyState);
        Assert.Null(model.BlockedBodyHtml);
        Assert.Null(model.BlockedBodyId);
        Assert.Empty(model.HiddenFields);
    }

    [Fact]
    public void ConfirmationModalModel_WithSingleFieldAndExtras_PutsSingleFieldFirst()
    {
        var model = new ConfirmationModalModel(
            "dialog", "Revoke", "Revoke", "Body",
            hiddenInputName: "secretId",
            hiddenInputId: "secret-id",
            hiddenInputValue: "42",
            hiddenFields: [new ModalHiddenField("PageNumber", Value: "2"), new ModalHiddenField("Filter")]);

        Assert.Equal(
            [
                new ModalHiddenField("secretId", "secret-id", "42"),
                new ModalHiddenField("PageNumber", null, "2"),
                new ModalHiddenField("Filter")
            ],
            model.HiddenFields);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ConfirmationModalModel_WithoutSingleFieldName_IgnoresSingleFieldIdAndValue(string? name)
    {
        var model = new ConfirmationModalModel(
            "dialog", "Revoke", "Revoke", "Body",
            hiddenInputName: name,
            hiddenInputId: "ignored",
            hiddenInputValue: "ignored");

        Assert.Empty(model.HiddenFields);
    }

    [Fact]
    public void ScopeChipsRowModel_ForSimpleList_CreatesUnlockedChipsWithDefaultRouteKeys()
    {
        var model = ScopeChipsRowModel.ForSimpleList(["email", "role"], "None", "RemoveClaim", "api1");

        Assert.Equal(["email", "role"], model.Items.Select(i => i.Text));
        Assert.All(model.Items, item =>
        {
            Assert.False(item.IsLocked);
            Assert.Null(item.LockReason);
        });
        Assert.Equal("None", model.EmptyStateText);
        Assert.Equal("RemoveClaim", model.HandlerName);
        Assert.Equal("api1", model.RouteNameValue);
        Assert.Equal("claimType", model.RouteParamKey);
        Assert.Equal("name", model.RouteNameKey);
    }

    [Fact]
    public void ScopeChipsRowModel_Constructor_UsesSameDefaultRouteKeysAsFactory()
    {
        var model = new ScopeChipsRowModel([], "None", "Remove", "api1");

        Assert.Equal("claimType", model.RouteParamKey);
        Assert.Equal("name", model.RouteNameKey);
    }

    [Fact]
    public void SecretRevealBannerModel_WithoutArgs_HasEmptyDescriptionArgs()
    {
        var model = new SecretRevealBannerModel("secret");

        Assert.Equal("secret", model.SecretValue);
        Assert.Null(model.ClientId);
        Assert.Null(model.Description);
        Assert.Empty(model.DescriptionArgs);
    }

    [Fact]
    public void BackLinkModel_WithNoArguments_PointsBackToIndex()
    {
        var model = new BackLinkModel();

        Assert.Equal("./Index", model.Page);
        Assert.Equal("Back to list", model.Text);
        Assert.Null(model.RouteValues);
    }

    [Fact]
    public void ScopeCheckboxGridModel_WithoutInputName_BindsToAllowedScopes()
    {
        var model = new ScopeCheckboxGridModel(["openid"], new List<string>(), "Scopes");

        Assert.Equal("Input.AllowedScopes", model.InputName);
        Assert.Equal("Scopes", model.Legend);
    }

    [Fact]
    public void ListFilterModel_WithoutInputName_BindsToFilter()
    {
        var model = new ListFilterModel("filter", "Search", "Type to search", null);

        Assert.Equal("Filter", model.InputName);
        Assert.Null(model.Value);
    }

    [Fact]
    public void AuthCardHeaderModel_WithoutDescription_LeavesItNull()
    {
        var model = new AuthCardHeaderModel("Sales", "Sign in");

        Assert.Equal("Sales", model.BrandSubtitle);
        Assert.Equal("Sign in", model.Title);
        Assert.Null(model.Description);
    }

    [Fact]
    public void AdminComponents_Required_ReadsFlagsFromViewDataOrDefaultsToNone()
    {
        var viewData = new Microsoft.AspNetCore.Mvc.ViewFeatures.ViewDataDictionary(
            new Microsoft.AspNetCore.Mvc.ModelBinding.EmptyModelMetadataProvider(),
            new Microsoft.AspNetCore.Mvc.ModelBinding.ModelStateDictionary());

        Assert.Equal(AdminComponent.None, AdminComponents.Required(viewData));

        viewData[AdminComponents.ViewDataKey] = AdminComponent.Tabs | AdminComponent.ResponsiveTable;
        Assert.Equal(AdminComponent.Tabs | AdminComponent.ResponsiveTable, AdminComponents.Required(viewData));
    }
}
