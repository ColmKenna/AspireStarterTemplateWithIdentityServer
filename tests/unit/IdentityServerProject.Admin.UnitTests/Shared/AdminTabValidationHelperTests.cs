using IdentityServerProject.Pages.Admin;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace IdentityServerProject.Admin.UnitTests.Shared;

public class AdminTabValidationHelperTests
{
    [Fact]
    public void ResolveActiveTab_ReturnsDefaultTab_WhenModelStateHasNoErrors()
    {
        var modelState = new ModelStateDictionary();
        modelState.SetModelValue("Input.AbsoluteRefreshTokenLifetime", "3600", "3600");

        int tab = modelState.ResolveActiveTab(
            0,
            new TabValidationRule<int>(0, "Input.AccessTokenLifetime"),
            new TabValidationRule<int>(1, "Input.AbsoluteRefreshTokenLifetime"));

        Assert.Equal(0, tab);
    }

    [Fact]
    public void ResolveActiveTab_ReturnsFirstMatchingTabInRuleOrder_WhenMultipleTabsHaveErrors()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("Input.AbsoluteRefreshTokenLifetime", "Out of range.");
        modelState.AddModelError("Input.AccessTokenLifetime", "Out of range.");

        int tab = modelState.ResolveActiveTab(
            0,
            new TabValidationRule<int>(0, "Input.AccessTokenLifetime"),
            new TabValidationRule<int>(1, "Input.AbsoluteRefreshTokenLifetime"));

        Assert.Equal(0, tab);
    }

    [Fact]
    public void ResolveActiveTab_MatchesExactIndexedAndDottedPrefixes_WithoutMatchingPartialIdentifiers()
    {
        var indexedState = new ModelStateDictionary();
        indexedState.AddModelError("Input.RedirectUris[0]", "Invalid URI.");

        int indexedTab = indexedState.ResolveActiveTab(
            0,
            new TabValidationRule<int>(0, "Input.GrantTypes"),
            new TabValidationRule<int>(1, "Input.RedirectUris"));
        Assert.Equal(1, indexedTab);

        var dottedState = new ModelStateDictionary();
        dottedState.AddModelError("CreateScope.ScopeDisplayName", "Too long.");

        string dottedTab = dottedState.ResolveActiveTab(
            "basics",
            new TabValidationRule<string>("basics", "Basics."),
            new TabValidationRule<string>("scopes", "CreateScope."));
        Assert.Equal("scopes", dottedTab);

        var partialState = new ModelStateDictionary();
        partialState.AddModelError("Input.NameDisplay", "Too long.");

        int partialTab = partialState.ResolveActiveTab(
            0,
            new TabValidationRule<int>(1, "Input.Name"));
        Assert.Equal(0, partialTab);
    }

    [Fact]
    public void ResolveActiveTab_ReturnsDefaultTab_WhenOnlyModelLevelErrorExists()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError(string.Empty, "General failure.");

        int tab = modelState.ResolveActiveTab(
            0,
            new TabValidationRule<int>(1, "Input.AllowOfflineAccess"));

        Assert.Equal(0, tab);
    }
}
