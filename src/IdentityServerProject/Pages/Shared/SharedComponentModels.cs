using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Identity;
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

/// <summary>
///     Renders a body string that is deliberately written as markup by the developer, while
///     keeping any runtime value out of the unencoded path.
/// </summary>
/// <remarks>
///     The body itself is trusted: it is a literal in a .cshtml file and is emitted through
///     Html.Raw so its tags render. Values that arrive at runtime are not trusted, so they are
///     passed separately as composite-format arguments, HTML-encoded here, and substituted in.
///     Interpolating a runtime value straight into the body string would bypass the encoder,
///     which is the mistake this shape exists to make hard.
/// </remarks>
public static class SafeMarkupBody
{
    public static IHtmlContent Render(string markup, IReadOnlyList<string> args, HtmlEncoder encoder)
    {
        if (args.Count == 0)
        {
            // No runtime values, so nothing to encode and no need to run composite formatting —
            // which also means a literal body may contain braces without being misread.
            return new HtmlString(markup);
        }

        object[] encoded = args.Select(arg => (object)encoder.Encode(arg ?? string.Empty)).ToArray();
        return new HtmlString(string.Format(CultureInfo.InvariantCulture, markup, encoded));
    }
}

public sealed class AuthCardHeaderModel(string brandSubtitle, string title, string? description = null)
{
    public string BrandSubtitle { get; } = brandSubtitle;
    public string Title { get; } = title;
    public string? Description { get; } = description;
}

public sealed class SecretRevealBannerModel(
    string? secretValue,
    string? clientId = null,
    string? description = null,
    IReadOnlyList<string>? descriptionArgs = null)
{
    public string? SecretValue { get; } = secretValue;
    public string? ClientId { get; } = clientId;

    /// <summary>Literal markup. Use <c>{0}</c> placeholders for runtime values; see <see cref="DescriptionArgs" />.</summary>
    public string? Description { get; } = description;

    /// <summary>Runtime values substituted into <see cref="Description" />, HTML-encoded on render.</summary>
    public IReadOnlyList<string> DescriptionArgs { get; } = descriptionArgs ?? [];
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

/// <summary>
///     One hidden field carried by a confirmation dialog's form. The id is optional and only
///     needed when script fills the value before the dialog opens.
/// </summary>
public sealed record ModalHiddenField(string Name, string? Id = null, string? Value = null);

public sealed class ConfirmationModalModel
{
    public string DialogId { get; }
    public string Title { get; }
    public string Handler { get; }
    public string? ConfirmWord { get; }
    public string SubmitText { get; }
    public string SubmitClass { get; }
    public string? SubmitId { get; }
    public string? RouteName { get; }
    /// <summary>
    ///     Every hidden field the form posts, in render order: the single-field parameters
    ///     first, then any extras. List pages use the extras to carry pagination and filter
    ///     state through the round trip.
    /// </summary>
    public IReadOnlyList<ModalHiddenField> HiddenFields { get; }
    /// <summary>Literal markup. Use <c>{0}</c> placeholders for runtime values; see <see cref="BodyArgs" />.</summary>
    public string BodyHtml { get; }

    /// <summary>Runtime values substituted into <see cref="BodyHtml" />, HTML-encoded on render.</summary>
    public IReadOnlyList<string> BodyArgs { get; }
    public string? BodyId { get; }

    /// <summary>Optional <c>data-state</c> on the body paragraph.</summary>
    public string? BodyState { get; }

    /// <summary>
    ///     Literal markup for a second, initially hidden paragraph explaining why the action
    ///     is blocked. Script swaps which of the two paragraphs is visible.
    /// </summary>
    public string? BlockedBodyHtml { get; }

    public string? BlockedBodyId { get; }

    public ConfirmationModalModel(
        string dialogId,
        string title,
        string handler,
        string bodyHtml,
        string? confirmWord = null,
        string submitText = "Confirm",
        string submitClass = "btn-danger",
        string? submitId = null,
        string? routeName = null,
        string? hiddenInputName = null,
        string? hiddenInputId = null,
        string? hiddenInputValue = null,
        string? bodyId = null,
        IReadOnlyList<string>? bodyArgs = null,
        IReadOnlyList<ModalHiddenField>? hiddenFields = null,
        string? bodyState = null,
        string? blockedBodyHtml = null,
        string? blockedBodyId = null)
    {
        DialogId = dialogId;
        Title = title;
        Handler = handler;
        BodyHtml = bodyHtml;
        ConfirmWord = confirmWord;
        SubmitText = submitText;
        SubmitClass = submitClass;
        SubmitId = submitId;
        RouteName = routeName;
        BodyId = bodyId;
        BodyArgs = bodyArgs ?? [];
        BodyState = bodyState;
        BlockedBodyHtml = blockedBodyHtml;
        BlockedBodyId = blockedBodyId;

        List<ModalHiddenField> fields = [];
        if (!string.IsNullOrEmpty(hiddenInputName))
            fields.Add(new ModalHiddenField(hiddenInputName, hiddenInputId, hiddenInputValue));
        if (hiddenFields is not null)
            fields.AddRange(hiddenFields);
        HiddenFields = fields;
    }
}

public sealed class BackLinkModel(
    string page = "./Index",
    string text = "Back to list",
    IDictionary<string, string>? routeValues = null)
{
    public string Page { get; } = page;
    public string Text { get; } = text;
    public IDictionary<string, string>? RouteValues { get; } = routeValues;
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

/// <summary>
///     One crumb in the header trail. Carries a Razor Page name rather than a URL so the
///     layout can generate the href through routing.
/// </summary>
/// <remarks>
///     Hand-written paths hid a real defect: Users/Details is declared <c>@page</c> with no
///     route template, so it lives at <c>?id=…</c>, but a breadcrumb wrote it as
///     <c>/Admin/Users/Details/{id}</c> — a path that matched no route. Routing knows each
///     page's real shape; a literal only knows what someone typed.
///     <para>A crumb with no <see cref="Page" /> renders as the current, unlinked item.</para>
/// </remarks>
public sealed record Breadcrumb(
    string Text,
    string? Page = null,
    IDictionary<string, string>? RouteValues = null);

/// <summary>
///     One breadcrumb with its position in the trail already decided, so the layout only
///     has to choose markup.
/// </summary>
public sealed record BreadcrumbTrailItem(
    string Text,
    string? Page,
    IDictionary<string, string>? RouteValues,
    bool IsLink,
    bool NeedsSeparator);

public static class BreadcrumbTrail
{
    private const string DefaultSiteName = "IdentityServer";
    private const string DefaultPageTitle = "Admin Console";

    /// <summary>
    ///     Resolves a trail for rendering. Every crumb but the first is preceded by a
    ///     separator, and the last crumb is the page being viewed, so it stays plain text
    ///     even when it names a page.
    /// </summary>
    public static IReadOnlyList<BreadcrumbTrailItem> Resolve(IEnumerable<Breadcrumb> crumbs)
    {
        List<Breadcrumb> trail = crumbs.ToList();

        return trail
            .Select((crumb, index) => new BreadcrumbTrailItem(
                crumb.Text,
                crumb.Page,
                crumb.RouteValues,
                IsLink: crumb.Page is not null && index < trail.Count - 1,
                NeedsSeparator: index > 0))
            .ToList();
    }

    /// <summary>
    ///     Formats the HTML document &lt;title&gt; in reverse specificity order from the page's
    ///     breadcrumb trail (dropping the leading "Admin" crumb and appending the site name).
    ///     Supports an explicit <paramref name="pageTitleOverride" /> and falls back to
    ///     <paramref name="title" /> or "Admin Console" when no specific crumbs are present.
    /// </summary>
    public static string FormatPageTitle(
        IEnumerable<Breadcrumb>? crumbs,
        string? title = null,
        string? pageTitleOverride = null,
        string siteName = DefaultSiteName,
        string defaultTitle = DefaultPageTitle)
    {
        if (!string.IsNullOrWhiteSpace(pageTitleOverride))
        {
            string trimmedOverride = pageTitleOverride.Trim();
            return trimmedOverride.Equals(siteName, StringComparison.OrdinalIgnoreCase) ||
                   trimmedOverride.EndsWith($" - {siteName}", StringComparison.OrdinalIgnoreCase)
                ? trimmedOverride
                : $"{trimmedOverride} - {siteName}";
        }

        if (crumbs is not null)
        {
            List<string> segments = crumbs
                .Select(c => c.Text?.Trim())
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Cast<string>()
                .ToList();

            if (segments.Count > 0 && segments[0].Equals("Admin", StringComparison.OrdinalIgnoreCase))
            {
                segments.RemoveAt(0);
            }

            if (segments.Count > 0)
            {
                segments.Reverse();
                segments.Add(siteName);
                return string.Join(" - ", segments);
            }
        }

        string fallback = !string.IsNullOrWhiteSpace(title) ? title.Trim() : defaultTitle;
        return $"{fallback} - {siteName}";
    }
}

/// <summary>
///     Which sidebar section the current request belongs to. Matched on the Razor Pages
///     route rather than the title, because titles vary per sub-page, and on segment
///     boundaries, so "/Admin/Apis" does not also light up on "/Admin/ApiScopes".
/// </summary>
public sealed class AdminNavigationState(string? currentPage)
{
    private readonly string _currentPage = currentPage ?? string.Empty;

    public bool IsActiveSection(string sectionPrefix) =>
        _currentPage.Length > 0 &&
        (_currentPage.Equals(sectionPrefix, StringComparison.OrdinalIgnoreCase) ||
         _currentPage.StartsWith(sectionPrefix + "/", StringComparison.OrdinalIgnoreCase));

    public string ItemClass(string sectionPrefix) =>
        IsActiveSection(sectionPrefix) ? "nav-item active" : "nav-item";

    public string? AriaCurrent(string sectionPrefix) =>
        IsActiveSection(sectionPrefix) ? "page" : null;
}

/// <summary>
///     Identifies the DOM element ID rendered by <c>_PasswordPolicyHint.cshtml</c> so form
///     inputs can link to it via <c>asp-help-id</c>.
/// </summary>
public sealed class PasswordPolicyHintModel(string elementId)
{
    public string ElementId { get; } = elementId;
}

/// <summary>
///     Formats ASP.NET Core Identity <see cref="PasswordOptions" /> into concise, human-readable
///     instructions for password creation and reset forms.
/// </summary>
public static class PasswordPolicyHint
{
    public static string Format(PasswordOptions? options)
    {
        PasswordOptions policy = options ?? new PasswordOptions();

        List<string> characterClasses = [];
        if (policy.RequireUppercase)
            characterClasses.Add("an uppercase letter");
        if (policy.RequireLowercase)
            characterClasses.Add("a lowercase letter");
        if (policy.RequireDigit)
            characterClasses.Add("a number");
        if (policy.RequireNonAlphanumeric)
            characterClasses.Add("a symbol");

        bool hasLength = policy.RequiredLength > 0;
        bool hasClasses = characterClasses.Count > 0;
        bool hasUniqueChars = policy.RequiredUniqueChars > 1;

        if (!hasLength && !hasClasses && !hasUniqueChars)
            return "No specific complexity requirements.";

        string uniqueClause = hasUniqueChars
            ? FormattableString.Invariant($"at least {policy.RequiredUniqueChars} unique characters")
            : string.Empty;

        if (hasLength)
        {
            string lengthClause = policy.RequiredLength == 1
                ? "At least 1 character"
                : FormattableString.Invariant($"At least {policy.RequiredLength} characters");

            if (hasClasses && hasUniqueChars)
                return $"{lengthClause}, including {JoinList(characterClasses)}, with {uniqueClause}.";
            if (hasClasses)
                return $"{lengthClause}, including {JoinList(characterClasses)}.";
            if (hasUniqueChars)
                return $"{lengthClause}, with {uniqueClause}.";

            return $"{lengthClause}.";
        }

        if (hasClasses)
        {
            return hasUniqueChars
                ? $"Must include {JoinList(characterClasses)}, with {uniqueClause}."
                : $"Must include {JoinList(characterClasses)}.";
        }

        return $"Must include {uniqueClause}.";
    }

    private static string JoinList(IReadOnlyList<string> items) => items.Count switch
    {
        1 => items[0],
        2 => $"{items[0]} and {items[1]}",
        _ => $"{string.Join(", ", items.Take(items.Count - 1))}, and {items[^1]}"
    };
}

/// <summary>
///     Formats token lifetime min/max bounds (in seconds) into concise instructions with
///     human-readable units (minutes, hours, or days) and an optional cross-field rule.
/// </summary>
public static class LifetimeRangeHint
{
    private const int SecondsPerMinute = 60;
    private const int SecondsPerHour = 3600;
    private const int SecondsPerDay = 86400;

    public static string Format(int minSeconds, int maxSeconds, string? additionalRule = null)
    {
        string baseRange = FormattableString.Invariant($"Between {minSeconds} and {maxSeconds} seconds");

        bool hasReadableUnits = HasReadableUnit(minSeconds) || HasReadableUnit(maxSeconds);
        string sentence = hasReadableUnits
            ? $"{baseRange} ({FormatDuration(minSeconds)} to {FormatDuration(maxSeconds)})."
            : $"{baseRange}.";

        if (string.IsNullOrWhiteSpace(additionalRule))
            return sentence;

        string trimmedRule = additionalRule.Trim();
        return $"{sentence} {trimmedRule}";
    }

    public static string FormatDuration(int seconds)
    {
        if (seconds > SecondsPerDay && seconds % SecondsPerDay == 0)
        {
            int days = seconds / SecondsPerDay;
            return FormattableString.Invariant($"{days} days");
        }

        if (seconds >= SecondsPerHour && seconds % SecondsPerHour == 0)
        {
            int hours = seconds / SecondsPerHour;
            return hours == 1
                ? "1 hour"
                : FormattableString.Invariant($"{hours} hours");
        }

        if (seconds >= SecondsPerMinute && seconds % SecondsPerMinute == 0)
        {
            int minutes = seconds / SecondsPerMinute;
            return minutes == 1
                ? "1 minute"
                : FormattableString.Invariant($"{minutes} minutes");
        }

        return seconds == 1
            ? "1 second"
            : FormattableString.Invariant($"{seconds} seconds");
    }

    private static bool HasReadableUnit(int seconds) =>
        seconds >= SecondsPerMinute && seconds % SecondsPerMinute == 0;
}
