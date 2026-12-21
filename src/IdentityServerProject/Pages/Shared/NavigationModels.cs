namespace IdentityServerProject.Pages.Shared;

public sealed class BackLinkModel(
    string page = "./Index",
    string text = "Back to list",
    IDictionary<string, string>? routeValues = null)
{
    public string Page { get; } = page;
    public string Text { get; } = text;
    public IDictionary<string, string>? RouteValues { get; } = routeValues;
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
            return FormatOverrideTitle(pageTitleOverride, siteName);

        List<string> segments = ExtractBreadcrumbSegments(crumbs);
        if (segments.Count > 0)
        {
            segments.Reverse();
            segments.Add(siteName);
            return string.Join(" - ", segments);
        }

        string fallback = !string.IsNullOrWhiteSpace(title) ? title.Trim() : defaultTitle;
        return $"{fallback} - {siteName}";
    }

    private static string FormatOverrideTitle(string pageTitleOverride, string siteName)
    {
        string trimmed = pageTitleOverride.Trim();
        bool alreadyHasSiteName =
            trimmed.Equals(siteName, StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith($" - {siteName}", StringComparison.OrdinalIgnoreCase);

        return alreadyHasSiteName ? trimmed : $"{trimmed} - {siteName}";
    }

    private static List<string> ExtractBreadcrumbSegments(IEnumerable<Breadcrumb>? crumbs)
    {
        if (crumbs is null)
            return [];

        List<string> segments = crumbs
            .Select(c => c.Text?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Cast<string>()
            .ToList();

        if (segments.Count > 0 && segments[0].Equals("Admin", StringComparison.OrdinalIgnoreCase))
            segments.RemoveAt(0);

        return segments;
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
