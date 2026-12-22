using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace IdentityServerProject.TagHelpers;

internal static class ValidationAriaHelpers
{
    private const string ErrorSuffix = "-error";

    internal static string? CreateSanitizedErrorId(string fullName)
    {
        string sanitized = TagBuilder.CreateSanitizedId(fullName, "_");
        return string.IsNullOrEmpty(sanitized) ? null : $"{sanitized}{ErrorSuffix}";
    }

    internal static bool IsErrorToken(string token) =>
        token.EndsWith(ErrorSuffix, StringComparison.OrdinalIgnoreCase);

    internal static string GetAttributeString(ReadOnlyTagHelperAttributeList attributes, string attributeName) =>
        attributes.TryGetAttribute(attributeName, out TagHelperAttribute? attribute)
            ? GetAttributeString(attribute)
            : string.Empty;

    internal static string? GetTrimmedAttributeString(ReadOnlyTagHelperAttributeList attributes, string attributeName) =>
        attributes.TryGetAttribute(attributeName, out TagHelperAttribute? attribute)
            ? GetAttributeString(attribute).Trim()
            : null;

    internal static string GetAttributeString(TagHelperAttribute attribute)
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
