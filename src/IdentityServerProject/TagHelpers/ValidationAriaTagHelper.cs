using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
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

        string? inputType = output.Attributes.TryGetAttribute("type", out TagHelperAttribute? typeAttribute)
            ? GetAttributeString(typeAttribute)
            : null;

        if (string.Equals(inputType, "hidden", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(inputType, "submit", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(inputType, "button", StringComparison.OrdinalIgnoreCase))
            return;

        ApplyAriaRequired(output, inputType);

        string existingDescribedBy = output.Attributes.TryGetAttribute("aria-describedby", out TagHelperAttribute? describedByAttr)
            ? GetAttributeString(describedByAttr)
            : string.Empty;

        List<string> tokens = existingDescribedBy
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        bool tokensModified = MergeHelpIds(tokens);
        bool hasModelError = false;

        string? fullName = ResolveModelStateKey(context, output);
        if (!string.IsNullOrEmpty(fullName) &&
            ViewContext.ModelState.TryGetValue(fullName, out ModelStateEntry? entry) &&
            entry.Errors.Count > 0)
        {
            hasModelError = true;
            output.Attributes.SetAttribute("aria-invalid", "true");

            string? errorId = ResolveErrorId(output, fullName, tokens);
            if (!string.IsNullOrWhiteSpace(errorId) && !tokens.Contains(errorId, StringComparer.Ordinal))
            {
                tokens.Add(errorId);
                tokensModified = true;
            }
        }

        if ((tokensModified || hasModelError) && tokens.Count > 0)
            output.Attributes.SetAttribute("aria-describedby", string.Join(" ", tokens));
    }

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
        if (helpTokens.Length == 0)
            return false;

        string? explicitErrorId = string.IsNullOrWhiteSpace(ValidationErrorId)
            ? null
            : ValidationErrorId.Trim();

        int insertIndex = tokens.FindIndex(token =>
            token.EndsWith("-error", StringComparison.OrdinalIgnoreCase) ||
            (explicitErrorId is not null && string.Equals(token, explicitErrorId, StringComparison.Ordinal)));

        bool modified = false;
        foreach (string helpToken in helpTokens)
        {
            if (tokens.Contains(helpToken, StringComparer.Ordinal))
                continue;

            if (insertIndex >= 0)
            {
                tokens.Insert(insertIndex, helpToken);
                insertIndex++;
            }
            else
            {
                tokens.Add(helpToken);
            }

            modified = true;
        }

        return modified;
    }

    private string? ResolveModelStateKey(TagHelperContext context, TagHelperOutput output)
    {
        if (For is not null)
            return ViewContext!.ViewData.TemplateInfo.GetFullHtmlFieldName(For.Name);

        if (string.IsNullOrWhiteSpace(ValidationErrorId))
            return null;

        string rawName = output.Attributes.TryGetAttribute("name", out TagHelperAttribute? nameAttribute)
            ? GetAttributeString(nameAttribute).Trim()
            : context.AllAttributes.TryGetAttribute("name", out TagHelperAttribute? contextNameAttribute)
                ? GetAttributeString(contextNameAttribute).Trim()
                : string.Empty;

        if (string.IsNullOrEmpty(rawName))
            return null;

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
        if (existingTokens.Any(token => token.EndsWith("-error", StringComparison.OrdinalIgnoreCase)))
            return null;

        if (For is not null)
        {
            string sanitizedFor = TagBuilder.CreateSanitizedId(fullName, "_");
            return string.IsNullOrEmpty(sanitizedFor) ? null : $"{sanitizedFor}-error";
        }

        if (output.Attributes.TryGetAttribute("id", out TagHelperAttribute? idAttribute))
        {
            string elementId = GetAttributeString(idAttribute).Trim();
            if (!string.IsNullOrEmpty(elementId))
                return $"{elementId}-error";
        }

        string sanitized = TagBuilder.CreateSanitizedId(fullName, "_");
        return string.IsNullOrEmpty(sanitized) ? null : $"{sanitized}-error";
    }

    private static string GetAttributeString(TagHelperAttribute attribute)
    {
        if (attribute.Value is null)
            return string.Empty;

        if (attribute.Value is string str)
            return str;

        if (attribute.Value is IHtmlContent htmlContent)
        {
            using var writer = new StringWriter();
            htmlContent.WriteTo(writer, HtmlEncoder.Default);
            return writer.ToString();
        }

        return attribute.Value.ToString() ?? string.Empty;
    }
}

/// <summary>
///     Assigns a deterministic fallback <c>id</c> to <c>&lt;span asp-validation-for="..."&gt;</c>
///     elements that do not already declare an explicit <c>id</c>, matching the error ID merged by
///     <see cref="ValidationAriaTagHelper" />.
/// </summary>
[HtmlTargetElement("span", Attributes = "asp-validation-for")]
public sealed class ValidationMessageIdTagHelper : TagHelper
{
    public override int Order => 1000;

    [HtmlAttributeName("asp-validation-for")]
    public ModelExpression? For { get; set; }

    [HtmlAttributeNotBound]
    [ViewContext]
    public ViewContext? ViewContext { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        if (For is null || ViewContext is null)
            return;

        if (output.Attributes.ContainsName("id"))
            return;

        string fullName = ViewContext.ViewData.TemplateInfo.GetFullHtmlFieldName(For.Name);
        if (string.IsNullOrEmpty(fullName))
            return;

        string sanitized = TagBuilder.CreateSanitizedId(fullName, "_");
        if (!string.IsNullOrEmpty(sanitized))
            output.Attributes.SetAttribute("id", $"{sanitized}-error");
    }
}
