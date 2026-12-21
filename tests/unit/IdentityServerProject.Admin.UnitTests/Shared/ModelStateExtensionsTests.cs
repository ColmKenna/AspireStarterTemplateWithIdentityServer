using IdentityServerProject.Pages.Admin;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace IdentityServerProject.Admin.UnitTests.Shared;

public class ModelStateExtensionsTests
{
    [Fact]
    public void AddErrors_MapsKeysDirectly_WhenNoPrefixIsProvided()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            ["Name"] = ["Name is required."],
            ["Input.ClientName"] = ["Client name is too long."]
        };

        modelState.AddErrors(errors);

        Assert.False(modelState.IsValid);
        Assert.Equal(["Name is required."], modelState["Name"]!.Errors.Select(e => e.ErrorMessage).ToArray());
        Assert.Equal(["Client name is too long."], modelState["Input.ClientName"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void AddErrors_PreservesMultipleMessagesPerKeyInOrder()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            ["Basics.Name"] = ["First error.", "Second error.", "Third error."]
        };

        modelState.AddErrors(errors);

        Assert.Equal(
            ["First error.", "Second error.", "Third error."],
            modelState["Basics.Name"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void AddErrors_KeepsEmptyKeysUnprefixed_WithOrWithoutPrefix()
    {
        var directModelState = new ModelStateDictionary();
        var prefixedModelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            [string.Empty] = ["General validation failure."]
        };

        directModelState.AddErrors(errors);
        prefixedModelState.AddErrors(errors, "Input.");

        Assert.Equal(["General validation failure."], directModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage).ToArray());
        Assert.Equal(["General validation failure."], prefixedModelState[string.Empty]!.Errors.Select(e => e.ErrorMessage).ToArray());
        Assert.False(prefixedModelState.ContainsKey("Input."));
    }

    [Fact]
    public void AddErrors_PrependsPrefix_ToNonEmptyUnprefixedKeys()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            ["ClientId"] = ["Client ID is already in use."],
            ["ClientName"] = ["Client name is required."]
        };

        modelState.AddErrors(errors, "Input.");

        Assert.False(modelState.ContainsKey("ClientId"));
        Assert.False(modelState.ContainsKey("ClientName"));
        Assert.Equal(["Client ID is already in use."], modelState["Input.ClientId"]!.Errors.Select(e => e.ErrorMessage).ToArray());
        Assert.Equal(["Client name is required."], modelState["Input.ClientName"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void AddErrors_DoesNotDoublePrefix_AlreadyPrefixedKeys()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            ["Input.ClientId"] = ["Client ID is invalid."],
            ["input.ClientName"] = ["Case-sensitive ordinal check."]
        };

        modelState.AddErrors(errors, "Input.");

        Assert.Equal(["Client ID is invalid."], modelState["Input.ClientId"]!.Errors.Select(e => e.ErrorMessage).ToArray());
        Assert.False(modelState.ContainsKey("Input.Input.ClientId"));
        Assert.Equal(["Case-sensitive ordinal check."], modelState["Input.input.ClientName"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void AddErrors_LeavesModelStateUntouched_WhenErrorsDictionaryIsEmpty()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>();

        modelState.AddErrors(errors, "Input.");

        Assert.True(modelState.IsValid);
        Assert.Empty(modelState);
    }

    [Fact]
    public void AddErrors_TreatsEmptyPrefixSameAsNull()
    {
        var modelState = new ModelStateDictionary();
        var errors = new Dictionary<string, string[]>
        {
            ["ClientId"] = ["Invalid client ID."]
        };

        modelState.AddErrors(errors, string.Empty);

        Assert.Equal(["Invalid client ID."], modelState["ClientId"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void FieldKey_FormatsPrefixedAndUnprefixedKeys()
    {
        Assert.Equal("Input.Name", ModelStateExtensions.FieldKey("Input", "Name"));
        Assert.Equal("Name", ModelStateExtensions.FieldKey(string.Empty, "Name"));
    }

    [Fact]
    public void AddFieldError_RecordsErrorUnderPrefixedKey()
    {
        var modelState = new ModelStateDictionary();

        modelState.AddFieldError("Input", "Name", "Scope name already exists.");

        Assert.False(modelState.ContainsKey("Name"));
        Assert.Equal(["Scope name already exists."],
            modelState["Input.Name"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Theory]
    [InlineData("email", "email")]
    [InlineData("  email  ", "email")]
    public void TryValidateClaimType_ReturnsTrueAndLeavesModelStateValid_WhenClaimTypeIsValid(
        string rawClaimType, string expectedValue)
    {
        var modelState = new ModelStateDictionary();

        bool isValid = modelState.TryValidateClaimType(rawClaimType, out ClaimType claimType);

        Assert.True(isValid);
        Assert.Equal(ClaimType.Create(expectedValue), claimType);
        Assert.True(modelState.IsValid);
        Assert.Empty(modelState);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryValidateClaimType_RecordsRequiredError_WhenClaimTypeIsEmpty(string? rawClaimType)
    {
        var modelState = new ModelStateDictionary();

        bool isValid = modelState.TryValidateClaimType(rawClaimType, out ClaimType claimType);

        Assert.False(isValid);
        Assert.True(claimType.IsEmpty);
        Assert.Equal(["Claim type is required."],
            modelState["Claim.ClaimType"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void TryValidateClaimType_RecordsMaxLengthError_WhenClaimTypeExceedsLimit()
    {
        var modelState = new ModelStateDictionary();
        string tooLong = new('c', ValidationConstants.MaxClaimTypeLength + 1);

        bool isValid = modelState.TryValidateClaimType(tooLong, out ClaimType claimType);

        Assert.False(isValid);
        Assert.False(claimType.IsValid);
        Assert.Equal([$"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters."],
            modelState["Claim.ClaimType"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void TryValidateClaimType_DoesNotDuplicateError_WhenModelStateAlreadyHasErrorForKey()
    {
        var modelState = new ModelStateDictionary();
        modelState.AddModelError("Claim.ClaimType", "The field ClaimType must be a string with a maximum length of 200.");
        string tooLong = new('c', ValidationConstants.MaxClaimTypeLength + 1);

        bool isValid = modelState.TryValidateClaimType(tooLong, out _);

        Assert.False(isValid);
        Assert.Equal(
            ["The field ClaimType must be a string with a maximum length of 200."],
            modelState["Claim.ClaimType"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }

    [Fact]
    public void TryValidateClaimType_UsesCustomKey_WhenSpecified()
    {
        var modelState = new ModelStateDictionary();

        bool isValid = modelState.TryValidateClaimType(string.Empty, out _, key: "Custom.ClaimType");

        Assert.False(isValid);
        Assert.False(modelState.ContainsKey("Claim.ClaimType"));
        Assert.Equal(["Claim type is required."],
            modelState["Custom.ClaimType"]!.Errors.Select(e => e.ErrorMessage).ToArray());
    }
}
