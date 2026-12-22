using System.ComponentModel.DataAnnotations;
using IdentityServerProject.TagHelpers;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.UnitTests.Shared;

public class ValidationAriaTagHelperTests
{
    private static readonly Lazy<IModelMetadataProvider> DataAnnotationsMetadataProvider = new(() =>
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMvcCore().AddDataAnnotations();
        return services.BuildServiceProvider().GetRequiredService<IModelMetadataProvider>();
    });

    private sealed class SampleFormModel
    {
        public string Username { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;

        [Required]
        public string RequiredField { get; set; } = string.Empty;

        public string? OptionalField { get; set; }
        public bool IsEnabled { get; set; }
    }

    private static IModelMetadataProvider CreateMetadataProvider(bool useDataAnnotations) =>
        useDataAnnotations ? DataAnnotationsMetadataProvider.Value : new EmptyModelMetadataProvider();

    private static (ValidationAriaTagHelper Helper, TagHelperContext Context, TagHelperOutput Output) CreateTagHelper(
        string tagName,
        string propertyName,
        string fieldName,
        string? modelError = null,
        TagHelperAttributeList? initialAttributes = null,
        string? explicitErrorId = null,
        string? htmlFieldPrefix = null,
        string? helpId = null,
        bool useDataAnnotations = false)
    {
        IModelMetadataProvider metadataProvider = CreateMetadataProvider(useDataAnnotations);
        ModelMetadata containerMetadata = metadataProvider.GetMetadataForType(typeof(SampleFormModel));
        ModelMetadata propertyMetadata = metadataProvider.GetMetadataForProperty(typeof(SampleFormModel), propertyName);
        var modelExplorer = new ModelExplorer(metadataProvider, new ModelExplorer(metadataProvider, containerMetadata, new SampleFormModel()), propertyMetadata, string.Empty);

        var viewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary());
        if (!string.IsNullOrEmpty(htmlFieldPrefix))
            viewData.TemplateInfo.HtmlFieldPrefix = htmlFieldPrefix;

        var viewContext = new ViewContext
        {
            ViewData = viewData
        };

        string fullFieldName = viewData.TemplateInfo.GetFullHtmlFieldName(fieldName);
        if (modelError is not null)
            viewContext.ModelState.AddModelError(fullFieldName, modelError);

        var helper = new ValidationAriaTagHelper
        {
            For = new ModelExpression(fieldName, modelExplorer),
            HelpId = helpId,
            ValidationErrorId = explicitErrorId,
            ViewContext = viewContext
        };

        TagHelperAttributeList attributes = initialAttributes ?? new TagHelperAttributeList();
        var context = new TagHelperContext(tagName, attributes, new Dictionary<object, object>(), "test-id");
        var output = new TagHelperOutput(
            tagName,
            new TagHelperAttributeList(attributes),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        return (helper, context, output);
    }

    [Fact]
    public void Process_ValidField_DoesNotAddAriaInvalidOrModifyDescribedBy()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", "username-help" }
        };
        var (helper, context, output) = CreateTagHelper("input", nameof(SampleFormModel.Username), "Input.Username", modelError: null, initialAttributes: attrs);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal("username-help", output.Attributes["aria-describedby"].Value);
    }

    [Theory]
    [InlineData("input", nameof(SampleFormModel.Username), "Input.Username", "Input_Username")]
    [InlineData("select", nameof(SampleFormModel.Role), "Input.Role", "Input_Role")]
    [InlineData("textarea", nameof(SampleFormModel.Description), "Input.Description", "Input_Description")]
    public void Process_InvalidControlWithoutDescribedBy_SetsAriaInvalidAndDefaultErrorId(
        string tagName,
        string propertyName,
        string fieldName,
        string elementId)
    {
        var attrs = new TagHelperAttributeList { { "id", elementId } };
        var (helper, context, output) = CreateTagHelper(tagName, propertyName, fieldName, modelError: "Field is required.", initialAttributes: attrs);

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal($"{elementId}-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingHelpText_MergesErrorIdNonDestructively()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "deleteConfirmInput" },
            { "aria-describedby", "delete-user-desc" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "DeleteConfirmation",
            modelError: "You must type DELETE to confirm.",
            initialAttributes: attrs,
            explicitErrorId: "delete-confirm-error");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("delete-user-desc delete-confirm-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingHelpTextAndNoExplicitErrorId_AppendsDerivedErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "client-id" },
            { "aria-describedby", "client-id-help" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.ClientId",
            modelError: "Client ID is required.",
            initialAttributes: attrs);

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("client-id-help Input_ClientId-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidAspForInputWithCustomId_DerivesSanitizedFullNameMatchingValidationMessageIdTagHelper()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "scope-name" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Name",
            modelError: "Scope name already exists.",
            initialAttributes: attrs);

        helper.Process(context, output);

        var messageHelper = new ValidationMessageIdTagHelper
        {
            For = helper.For,
            ViewContext = helper.ViewContext
        };
        var spanOutput = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        messageHelper.Process(
            new TagHelperContext("span", new TagHelperAttributeList(), new Dictionary<object, object>(), "span-id"),
            spanOutput);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("Input_Name-error", output.Attributes["aria-describedby"].Value);
        Assert.Equal("Input_Name-error", spanOutput.Attributes["id"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExistingErrorId_PreservesItWithoutAddingDuplicateOrDanglingId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", new HtmlString("username-error") }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: "Username is required.",
            initialAttributes: attrs);

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("username-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithExplicitErrorIdAlreadyPresent_DoesNotDuplicateToken()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", "client-id-help client-id-error" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: "Client ID is required.",
            initialAttributes: attrs,
            explicitErrorId: "client-id-error");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("client-id-help client-id-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_HiddenInput_IsSkipped()
    {
        var attrs = new TagHelperAttributeList
        {
            { "type", "hidden" },
            { "id", "Input_Username" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: "Invalid",
            initialAttributes: attrs);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_HtmlFieldPrefix_ResolvesFullModelStateKey()
    {
        var attrs = new TagHelperAttributeList { { "id", "Input_Username" } };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Username",
            modelError: "Required",
            initialAttributes: attrs,
            htmlFieldPrefix: "Input");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("Input_Username-error", output.Attributes["aria-describedby"].Value);
    }

    private static (ValidationAriaTagHelper Helper, TagHelperContext Context, TagHelperOutput Output) CreateNameOnlyTagHelper(
        string tagName,
        string? nameAttribute,
        string? explicitErrorId,
        string? modelErrorKey = null,
        string? modelError = null,
        TagHelperAttributeList? additionalAttributes = null,
        string? htmlFieldPrefix = null)
    {
        var metadataProvider = new EmptyModelMetadataProvider();
        var viewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary());
        if (!string.IsNullOrEmpty(htmlFieldPrefix))
            viewData.TemplateInfo.HtmlFieldPrefix = htmlFieldPrefix;

        var viewContext = new ViewContext { ViewData = viewData };
        if (modelErrorKey is not null && modelError is not null)
            viewContext.ModelState.AddModelError(modelErrorKey, modelError);

        var helper = new ValidationAriaTagHelper
        {
            For = null,
            ValidationErrorId = explicitErrorId,
            ViewContext = viewContext
        };

        var attributes = new TagHelperAttributeList();
        if (nameAttribute is not null)
            attributes.Add("name", nameAttribute);
        if (additionalAttributes is not null)
        {
            foreach (TagHelperAttribute attr in additionalAttributes)
                attributes.Add(attr);
        }

        var context = new TagHelperContext(tagName, attributes, new Dictionary<object, object>(), "name-test-id");
        var output = new TagHelperOutput(
            tagName,
            new TagHelperAttributeList(attributes),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        return (helper, context, output);
    }

    [Fact]
    public void Process_NameWithValidationErrorId_ValidField_DoesNotAddAriaInvalid()
    {
        var additional = new TagHelperAttributeList { { "aria-describedby", "redirect-uris-container-error" } };
        var (helper, context, output) = CreateNameOnlyTagHelper(
            "input",
            "Input.RedirectUris",
            "redirect-uris-container-error",
            additionalAttributes: additional);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal("redirect-uris-container-error", output.Attributes["aria-describedby"].Value);
        Assert.Equal("Input.RedirectUris", output.Attributes["name"].Value);
    }

    [Fact]
    public void Process_NameWithValidationErrorId_InvalidField_SetsAriaInvalidAndPreservesDescribedByWithoutDuplicates()
    {
        var additional = new TagHelperAttributeList { { "aria-describedby", "redirect-uris-container-error" } };
        var (helper, context, output) = CreateNameOnlyTagHelper(
            "input",
            "Input.RedirectUris",
            "redirect-uris-container-error",
            modelErrorKey: "Input.RedirectUris",
            modelError: "Each Redirect URI must be an absolute HTTP or HTTPS URL.",
            additionalAttributes: additional);

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("redirect-uris-container-error", output.Attributes["aria-describedby"].Value);
        Assert.Equal("Input.RedirectUris", output.Attributes["name"].Value);
    }

    [Fact]
    public void Process_NameWithValidationErrorId_InvalidFieldWithoutExistingDescribedBy_AddsErrorId()
    {
        var (helper, context, output) = CreateNameOnlyTagHelper(
            "input",
            "Input.CorsOrigins",
            "cors-origins-container-error",
            modelErrorKey: "Input.CorsOrigins",
            modelError: "Invalid CORS origin.");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("cors-origins-container-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_NameWithoutValidationErrorIdAndWithoutAspFor_IsSkipped()
    {
        var (helper, context, output) = CreateNameOnlyTagHelper(
            "input",
            "Input.RedirectUris",
            explicitErrorId: null,
            modelErrorKey: "Input.RedirectUris",
            modelError: "Invalid URI.");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Theory]
    [InlineData("hidden")]
    [InlineData("submit")]
    [InlineData("button")]
    public void Process_HiddenSubmitAndButtonInputs_AreSkipped(string inputType)
    {
        var additional = new TagHelperAttributeList { { "type", inputType } };
        var (helper, context, output) = CreateNameOnlyTagHelper(
            "input",
            "Input.RedirectUris",
            "redirect-uris-container-error",
            modelErrorKey: "Input.RedirectUris",
            modelError: "Invalid",
            additionalAttributes: additional);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_AspForAndNameAndValidationErrorIdPresent_DoesNotDuplicateDescribedByTokens()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "delete-confirmation" },
            { "name", "DeleteConfirmation" },
            { "aria-describedby", "delete-confirmation-error" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "DeleteConfirmation",
            modelError: "Type DELETE exactly.",
            initialAttributes: attrs,
            explicitErrorId: "delete-confirmation-error");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("delete-confirmation-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void ValidationMessageIdTagHelper_SetsDefaultIdWhenMissing_AndPreservesExplicitId()
    {
        var metadataProvider = new EmptyModelMetadataProvider();
        ModelMetadata containerMetadata = metadataProvider.GetMetadataForType(typeof(SampleFormModel));
        ModelMetadata propertyMetadata = metadataProvider.GetMetadataForProperty(typeof(SampleFormModel), nameof(SampleFormModel.Username));
        var modelExplorer = new ModelExplorer(metadataProvider, new ModelExplorer(metadataProvider, containerMetadata, new SampleFormModel()), propertyMetadata, string.Empty);

        var viewContext = new ViewContext
        {
            ViewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary())
        };

        var helper = new ValidationMessageIdTagHelper
        {
            For = new ModelExpression("Input.Username", modelExplorer),
            ViewContext = viewContext
        };

        var outputWithoutId = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        helper.Process(new TagHelperContext("span", new TagHelperAttributeList(), new Dictionary<object, object>(), "id-1"), outputWithoutId);
        Assert.Equal("Input_Username-error", outputWithoutId.Attributes["id"].Value);

        var outputWithExplicitId = new TagHelperOutput(
            "span",
            new TagHelperAttributeList { { "id", "username-error" } },
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        helper.Process(new TagHelperContext("span", new TagHelperAttributeList(), new Dictionary<object, object>(), "id-2"), outputWithExplicitId);
        Assert.Equal("username-error", outputWithExplicitId.Attributes["id"].Value);
    }

    [Fact]
    public void Process_ValidFieldWithHelpId_SetsAriaDescribedByOnInitialGet()
    {
        var attrs = new TagHelperAttributeList { { "id", "Input_Role" } };
        var (helper, context, output) = CreateTagHelper(
            "select",
            nameof(SampleFormModel.Role),
            "Input.Role",
            modelError: null,
            initialAttributes: attrs,
            helpId: "refresh-usage-reuse-help refresh-usage-onetime-help");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal("refresh-usage-reuse-help refresh-usage-onetime-help", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_ValidFieldWithHelpIdAndExistingErrorId_InsertsHelpIdBeforeErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", "access-token-lifetime-error" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: null,
            initialAttributes: attrs,
            helpId: "access-token-lifetime-help");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal("access-token-lifetime-help access-token-lifetime-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithMultipleHelpIds_PlacesHelpIdsBeforeAppendedErrorId()
    {
        var attrs = new TagHelperAttributeList { { "id", "Input_Role" } };
        var (helper, context, output) = CreateTagHelper(
            "select",
            nameof(SampleFormModel.Role),
            "Input.Role",
            modelError: "Invalid selection.",
            initialAttributes: attrs,
            helpId: "help-one help-two");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("help-one help-two Input_Role-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_InvalidFieldWithHelpIdAlreadyPresent_DeduplicatesAndPreservesErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", "client-id-help client-id-error" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: "Client ID is required.",
            initialAttributes: attrs,
            helpId: "client-id-help");

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("client-id-help client-id-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_RequiredMetadata_EmitsAriaRequiredOnValidGetAndInvalidPost()
    {
        var validAttrs = new TagHelperAttributeList { { "id", "Input_RequiredField" } };
        var (validHelper, validContext, validOutput) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.RequiredField),
            "Input.RequiredField",
            modelError: null,
            initialAttributes: validAttrs,
            useDataAnnotations: true);

        validHelper.Process(validContext, validOutput);
        Assert.Equal("true", validOutput.Attributes["aria-required"].Value);
        Assert.False(validOutput.Attributes.ContainsName("aria-invalid"));

        var invalidAttrs = new TagHelperAttributeList { { "id", "Input_RequiredField" } };
        var (invalidHelper, invalidContext, invalidOutput) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.RequiredField),
            "Input.RequiredField",
            modelError: "Required",
            initialAttributes: invalidAttrs,
            useDataAnnotations: true);

        invalidHelper.Process(invalidContext, invalidOutput);
        Assert.Equal("true", invalidOutput.Attributes["aria-required"].Value);
        Assert.Equal("true", invalidOutput.Attributes["aria-invalid"].Value);
    }

    [Fact]
    public void Process_RequiredHtmlAttribute_EmitsAriaRequiredWithoutMetadataRequired()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_OptionalField" },
            { "required", string.Empty }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.OptionalField),
            "Input.OptionalField",
            modelError: null,
            initialAttributes: attrs,
            useDataAnnotations: true);

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-required"].Value);
    }

    [Fact]
    public void Process_ExplicitAriaRequiredAttribute_IsNotClobbered()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_RequiredField" },
            { "required", string.Empty },
            { "aria-required", "false" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.RequiredField),
            "Input.RequiredField",
            modelError: null,
            initialAttributes: attrs,
            useDataAnnotations: true);

        helper.Process(context, output);

        Assert.Equal("false", output.Attributes["aria-required"].Value);
    }

    [Fact]
    public void Process_BooleanCheckbox_DoesNotEmitAriaRequiredUnlessRequiredAttributeIsPresent()
    {
        var optionalCheckboxAttrs = new TagHelperAttributeList
        {
            { "type", "checkbox" },
            { "id", "Input_IsEnabled" }
        };
        var (optHelper, optContext, optOutput) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.IsEnabled),
            "Input.IsEnabled",
            modelError: null,
            initialAttributes: optionalCheckboxAttrs,
            useDataAnnotations: true);

        optHelper.Process(optContext, optOutput);
        Assert.False(optOutput.Attributes.ContainsName("aria-required"));

        var requiredCheckboxAttrs = new TagHelperAttributeList
        {
            { "type", "checkbox" },
            { "id", "Input_IsEnabled" },
            { "required", string.Empty }
        };
        var (reqHelper, reqContext, reqOutput) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.IsEnabled),
            "Input.IsEnabled",
            modelError: null,
            initialAttributes: requiredCheckboxAttrs,
            useDataAnnotations: true);

        reqHelper.Process(reqContext, reqOutput);
        Assert.Equal("true", reqOutput.Attributes["aria-required"].Value);
    }

    [Fact]
    public void Process_HiddenInputWithHelpIdAndRequired_IsSkipped()
    {
        var attrs = new TagHelperAttributeList
        {
            { "type", "hidden" },
            { "id", "Input_RequiredField" },
            { "required", string.Empty }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.RequiredField),
            "Input.RequiredField",
            modelError: "Invalid",
            initialAttributes: attrs,
            helpId: "some-help",
            useDataAnnotations: true);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-required"));
        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_HtmlContentHiddenType_IsSkipped()
    {
        var attrs = new TagHelperAttributeList
        {
            { "type", new HtmlString("hidden") },
            { "id", "Input_Username" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: "Invalid",
            initialAttributes: attrs);

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_HtmlContentNameInContextAllAttributesWithHtmlFieldPrefix_ResolvesPrefixedModelStateKey()
    {
        var metadataProvider = new EmptyModelMetadataProvider();
        var viewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary());
        viewData.TemplateInfo.HtmlFieldPrefix = "Input";

        var viewContext = new ViewContext { ViewData = viewData };
        viewContext.ModelState.AddModelError("Input.RedirectUris", "Invalid URI.");

        var helper = new ValidationAriaTagHelper
        {
            For = null,
            ValidationErrorId = "  redirect-uris-error  ",
            ViewContext = viewContext
        };

        var contextAttributes = new TagHelperAttributeList
        {
            { "name", new HtmlString("  RedirectUris  ") }
        };
        var context = new TagHelperContext("input", contextAttributes, new Dictionary<object, object>(), "ctx-name-id");
        var output = new TagHelperOutput(
            "input",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));

        helper.Process(context, output);

        Assert.Equal("true", output.Attributes["aria-invalid"].Value);
        Assert.Equal("redirect-uris-error", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void Process_WhitespaceOnlyHelpId_DoesNotModifyDescribedBy()
    {
        var attrs = new TagHelperAttributeList { { "id", "Input_Username" } };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: null,
            initialAttributes: attrs,
            helpId: "   \t  ");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-describedby"));
    }

    [Fact]
    public void Process_HelpIdWithExistingExplicitValidationErrorIdWithoutErrorSuffix_InsertsHelpIdBeforeExplicitErrorId()
    {
        var attrs = new TagHelperAttributeList
        {
            { "id", "Input_Username" },
            { "aria-describedby", "custom-validation-msg" }
        };
        var (helper, context, output) = CreateTagHelper(
            "input",
            nameof(SampleFormModel.Username),
            "Input.Username",
            modelError: null,
            initialAttributes: attrs,
            explicitErrorId: "custom-validation-msg",
            helpId: "username-help");

        helper.Process(context, output);

        Assert.False(output.Attributes.ContainsName("aria-invalid"));
        Assert.Equal("username-help custom-validation-msg", output.Attributes["aria-describedby"].Value);
    }

    [Fact]
    public void ValidationMessageIdTagHelper_WithHtmlFieldPrefix_SetsPrefixedSanitizedId_AndSkipsWhenNullContext()
    {
        var metadataProvider = new EmptyModelMetadataProvider();
        ModelMetadata containerMetadata = metadataProvider.GetMetadataForType(typeof(SampleFormModel));
        ModelMetadata propertyMetadata = metadataProvider.GetMetadataForProperty(typeof(SampleFormModel), nameof(SampleFormModel.Username));
        var modelExplorer = new ModelExplorer(metadataProvider, new ModelExplorer(metadataProvider, containerMetadata, new SampleFormModel()), propertyMetadata, string.Empty);

        var viewData = new ViewDataDictionary<SampleFormModel>(metadataProvider, new ModelStateDictionary());
        viewData.TemplateInfo.HtmlFieldPrefix = "Input";
        var viewContext = new ViewContext { ViewData = viewData };

        var helper = new ValidationMessageIdTagHelper
        {
            For = new ModelExpression("Username", modelExplorer),
            ViewContext = viewContext
        };

        var output = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        helper.Process(new TagHelperContext("span", new TagHelperAttributeList(), new Dictionary<object, object>(), "span-prefix"), output);
        Assert.Equal("Input_Username-error", output.Attributes["id"].Value);

        var nullContextHelper = new ValidationMessageIdTagHelper
        {
            For = new ModelExpression("Username", modelExplorer),
            ViewContext = null
        };
        var skippedOutput = new TagHelperOutput(
            "span",
            new TagHelperAttributeList(),
            (_, _) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
        nullContextHelper.Process(new TagHelperContext("span", new TagHelperAttributeList(), new Dictionary<object, object>(), "span-null"), skippedOutput);
        Assert.False(skippedOutput.Attributes.ContainsName("id"));
    }
}
