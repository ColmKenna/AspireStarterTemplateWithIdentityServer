using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace IdentityServerProject.TagHelpers;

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

        string? errorId = ValidationAriaHelpers.CreateSanitizedErrorId(fullName);
        if (errorId is not null)
            output.Attributes.SetAttribute("id", errorId);
    }
}
