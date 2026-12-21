using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace IdentityServerProject.Pages.Shared;

/// <summary>
///     Web component modules a page needs. The shared admin layout loads only what the page
///     declares, so a page using neither component requests neither module.
/// </summary>
[Flags]
public enum AdminComponent
{
    None = 0,
    ResponsiveTable = 1,
    Tabs = 2
}

public static class AdminComponents
{
    /// <summary>Pages declare their requirement as <c>ViewData["AdminComponents"]</c>.</summary>
    public const string ViewDataKey = "AdminComponents";

    public static AdminComponent Required(ViewDataDictionary viewData) =>
        viewData[ViewDataKey] as AdminComponent? ?? AdminComponent.None;
}

public sealed class UriInputSectionModel(
    string label,
    string inputName,
    string containerId,
    string placeholder,
    string ariaLabel,
    string buttonText,
    ICollection<string> values)
{
    public string Label { get; } = label;
    public string InputName { get; } = inputName;
    public string ContainerId { get; } = containerId;
    public string Placeholder { get; } = placeholder;
    public string AriaLabel { get; } = ariaLabel;
    public string ButtonText { get; } = buttonText;
    public ICollection<string> Values { get; } = values;
}

public sealed class ScopeChipItem(string text, bool isLocked = false, string? lockReason = null)
{
    public string Text { get; } = text;
    public bool IsLocked { get; } = isLocked;
    public string? LockReason { get; } = lockReason;
}

public sealed class ScopeChipsRowModel(
    IReadOnlyList<ScopeChipItem> items,
    string emptyStateText,
    string handlerName,
    string routeNameValue,
    string routeParamKey = ScopeChipsRowModel.DefaultRouteParamKey,
    string routeNameKey = ScopeChipsRowModel.DefaultRouteNameKey)
{
    private const string DefaultRouteParamKey = "claimType";
    private const string DefaultRouteNameKey = "name";

    public IReadOnlyList<ScopeChipItem> Items { get; } = items;
    public string EmptyStateText { get; } = emptyStateText;
    public string HandlerName { get; } = handlerName;
    public string RouteNameValue { get; } = routeNameValue;
    public string RouteParamKey { get; } = routeParamKey;
    public string RouteNameKey { get; } = routeNameKey;

    public static ScopeChipsRowModel ForSimpleList(
        IEnumerable<string> items,
        string emptyStateText,
        string handlerName,
        string routeNameValue,
        string routeParamKey = DefaultRouteParamKey,
        string routeNameKey = DefaultRouteNameKey) =>
        new(
            items.Select(i => new ScopeChipItem(i)).ToList(),
            emptyStateText,
            handlerName,
            routeNameValue,
            routeParamKey,
            routeNameKey);
}

/// <summary>
///     A grid of scope checkboxes bound to one collection property.
/// </summary>
/// <remarks>
///     Covers the plain case only. The identity-resource grid on the Client Permissions page
///     looks similar but is not the same component: "openid" there renders a disabled checkbox
///     plus a hidden input and a required marker, because it cannot be deselected. Folding that
///     branch in would make this partial answer a question it should not know about.
/// </remarks>
public sealed class ScopeCheckboxGridModel(
    IEnumerable<string> scopes,
    ICollection<string> selected,
    string legend,
    string inputName = "Input.AllowedScopes")
{
    public IEnumerable<string> Scopes { get; } = scopes;
    public ICollection<string> Selected { get; } = selected;

    /// <summary>
    ///     Names the checkbox group for assistive technology. Every call site already shows a
    ///     heading or tab label, so the legend is rendered visually hidden rather than repeated.
    /// </summary>
    public string Legend { get; } = legend;

    public string InputName { get; } = inputName;
}

/// <summary>
///     The single-input filter form on a list page. Clear renders only while a filter is
///     active, matching the two multi-field filters that already behaved this way.
/// </summary>
public sealed class ListFilterModel(
    string inputId,
    string labelText,
    string placeholder,
    string? value,
    string inputName = "Filter")
{
    public string InputId { get; } = inputId;
    public string LabelText { get; } = labelText;
    public string Placeholder { get; } = placeholder;
    public string? Value { get; } = value;
    public string InputName { get; } = inputName;
}
