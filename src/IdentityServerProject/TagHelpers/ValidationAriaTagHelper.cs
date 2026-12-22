using System.Collections.Frozen;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace IdentityServerProject.TagHelpers;

/// <summary>
///     Applies <c>aria-required="true"</c> for required fields, merges <c>asp-help-id</c> tokens into
///     <c>aria-describedby</c> before any validation error ID, and applies <c>aria-invalid="true"</c>
///     and a validation error ID whenever <see cref="ViewContext" /> contains model state errors for the
///     bound field.
/// </summary>
[HtmlTargetElement("input", Attributes = "asp-for")]
[HtmlTargetElement("select", Attributes = "asp-for")]
[HtmlTargetElement("textarea", Attributes = "asp-for")]
[HtmlTargetElement("input", Attributes = "name,asp-validation-error-id")]
[HtmlTargetElement("select", Attributes = "name,asp-validation-error-id")]
[HtmlTargetElement("textarea", Attributes = "name,asp-validation-error-id")]
public sealed class ValidationAriaTagHelper : TagHelper
{
    private static readonly FrozenSet<string> IgnoredInputTypes = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "hidden",
        "submit",
        "button");

    /// <summary>
    ///     Run after built-in ASP.NET Core form TagHelpers so generated <c>id</c> and <c>name</c>
    ///     attributes are already present on <see cref="TagHelperOutput.Attributes" />.
    /// </summary>
    public override int Order => 1000;

    [HtmlAttributeName("asp-for")]
    public ModelExpression? For { get; set; }

    /// <summary>
    ///     Optional space-separated IDs of help text elements to merge into <c>aria-describedby</c>
    ///     in document order before any validation error ID.
    /// </summary>
    [HtmlAttributeName("asp-help-id")]
    public string? HelpId { get; set; }

    /// <summary>
    ///     Optional explicit ID of the validation message element to merge into <c>aria-describedby</c>
    ///     when the field is invalid.
    /// </summary>
    [HtmlAttributeName("asp-validation-error-id")]
    public string? ValidationErrorId { get; set; }

    [HtmlAttributeNotBound]
    [ViewContext]
    public ViewContext? ViewContext { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (ViewContext is null)
            return;

        string inputType = ValidationAriaHelpers.GetAttributeString(output.Attributes, "type");
        if (IsIgnoredInputType(inputType))
            return;

        ApplyAriaRequired(output, inputType);

        string existingDescribedBy = ValidationAriaHelpers.GetAttributeString(output.Attributes, "aria-describedby");
        List<string> tokens = existingDescribedBy
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        bool shouldWriteDescribedBy = MergeHelpIds(tokens);
        shouldWriteDescribedBy |= ApplyValidationError(context, output, tokens);

        if (shouldWriteDescribedBy && tokens.Count > 0)
            output.Attributes.SetAttribute("aria-describedby", string.Join(" ", tokens));
    }

    private static bool IsIgnoredInputType(string? inputType) =>
        !string.IsNullOrEmpty(inputType) && IgnoredInputTypes.Contains(inputType);

    private void ApplyAriaRequired(TagHelperOutput output, string? inputType)
    {
        if (output.Attributes.ContainsName("aria-required"))
            return;

        bool hasRequiredAttribute = output.Attributes.ContainsName("required");
        bool isCheckbox = string.Equals(inputType, "checkbox", StringComparison.OrdinalIgnoreCase);
        bool isMetadataRequired = !isCheckbox && For is not null && For.Metadata.IsRequired;

        if (hasRequiredAttribute || isMetadataRequired)
            output.Attributes.SetAttribute("aria-required", "true");
    }

    private bool MergeHelpIds(List<string> tokens)
    {
        if (string.IsNullOrWhiteSpace(HelpId))
            return false;

        string[] helpTokens = HelpId.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int insertIndex = FindErrorTokenInsertIndex(tokens, ValidationErrorId);

        bool modified = false;
        foreach (string helpToken in helpTokens)
        {
            if (tokens.Contains(helpToken, StringComparer.Ordinal))
                continue;

            if (insertIndex >= 0)
                tokens.Insert(insertIndex++, helpToken);
            else
                tokens.Add(helpToken);

            modified = true;
        }

        return modified;
    }

    private static int FindErrorTokenInsertIndex(List<string> tokens, string? explicitErrorId)
    {
        string? trimmedErrorId = string.IsNullOrWhiteSpace(explicitErrorId) ? null : explicitErrorId.Trim();
        return tokens.FindIndex(token =>
            ValidationAriaHelpers.IsErrorToken(token) ||
            (trimmedErrorId is not null && string.Equals(token, trimmedErrorId, StringComparison.Ordinal)));
    }

    private bool ApplyValidationError(TagHelperContext context, TagHelperOutput output, List<string> tokens)
    {
        string? fullName = ResolveModelStateKey(context, output);
        if (string.IsNullOrEmpty(fullName) ||
            !ViewContext!.ModelState.TryGetValue(fullName, out ModelStateEntry? entry) ||
            entry.Errors.Count == 0)
            return false;

        output.Attributes.SetAttribute("aria-invalid", "true");

        string? errorId = ResolveErrorId(output, fullName, tokens);
        if (!string.IsNullOrWhiteSpace(errorId) && !tokens.Contains(errorId, StringComparer.Ordinal))
            tokens.Add(errorId);

        return true;
    }

    private string? ResolveModelStateKey(TagHelperContext context, TagHelperOutput output)
    {
        if (For is not null)
            return ViewContext!.ViewData.TemplateInfo.GetFullHtmlFieldName(For.Name);

        if (string.IsNullOrWhiteSpace(ValidationErrorId))
            return null;

        string? rawName = ValidationAriaHelpers.GetTrimmedAttributeString(output.Attributes, "name")
            ?? ValidationAriaHelpers.GetTrimmedAttributeString(context.AllAttributes, "name");

        if (string.IsNullOrEmpty(rawName))
            return null;

        return ResolvePrefixedModelStateKey(rawName);
    }

    private string ResolvePrefixedModelStateKey(string rawName)
    {
        if (ViewContext!.ModelState.ContainsKey(rawName))
            return rawName;

        string prefixedName = ViewContext.ViewData.TemplateInfo.GetFullHtmlFieldName(rawName);
        return ViewContext.ModelState.ContainsKey(prefixedName) ? prefixedName : rawName;
    }

    private string? ResolveErrorId(TagHelperOutput output, string fullName, List<string> existingTokens)
    {
        if (!string.IsNullOrWhiteSpace(ValidationErrorId))
            return ValidationErrorId.Trim();

        // Pages that already wire an explicit validation error span (e.g. aria-describedby="username-error")
        // should keep that reference without introducing a second unreferenced ID.
        if (existingTokens.Any(ValidationAriaHelpers.IsErrorToken))
            return null;

        if (For is not null)
            return ValidationAriaHelpers.CreateSanitizedErrorId(fullName);

        string? elementId = ValidationAriaHelpers.GetTrimmedAttributeString(output.Attributes, "id");
        if (!string.IsNullOrEmpty(elementId))
            return $"{elementId}-error";

        return ValidationAriaHelpers.CreateSanitizedErrorId(fullName);
    }
}
