using System.Text.RegularExpressions;

namespace IdentityServerProject.Admin.UnitTests.Shared;

/// <summary>
///     Guards the admin sidebar stylesheet contract so expanded sidebar labels can wrap
///     cleanly under WCAG 2.2 SC 1.4.12 (Text Spacing) and SC 1.4.4 (Resize Text) while
///     keeping single-line clipping scoped strictly to the desktop collapsed rail.
/// </summary>
public class AdminSidebarCssContractTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex WhitespaceRegex = new(@"\s+", RegexOptions.Compiled);

    private static string ReadAdminCss()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null &&
               !Directory.Exists(Path.Combine(directory.FullName, "src", "IdentityServerProject")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        string cssPath = Path.Combine(
            directory!.FullName,
            "src",
            "IdentityServerProject",
            "wwwroot",
            "css",
            "admin.css");

        Assert.True(File.Exists(cssPath), $"admin.css not found at {cssPath}");
        return CommentRegex.Replace(File.ReadAllText(cssPath), string.Empty);
    }

    private static string Normalize(string value) =>
        WhitespaceRegex.Replace(value.Trim(), " ");

    private static Dictionary<string, string> ParseDeclarations(string body)
    {
        var declarations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string raw in body.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = raw.IndexOf(':');
            if (colon < 0) continue;

            string property = raw[..colon].Trim().ToLowerInvariant();
            string value = Normalize(raw[(colon + 1)..]);
            if (property.Length > 0)
            {
                declarations[property] = value;
            }
        }

        return declarations;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseRules(string css)
    {
        var rules = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        int i = 0;
        int n = css.Length;

        while (i < n)
        {
            while (i < n && char.IsWhiteSpace(css[i])) i++;
            if (i >= n) break;

            if (css[i] == '@')
            {
                int atBrace = css.IndexOf('{', i);
                int atSemi = css.IndexOf(';', i);
                if (atSemi != -1 && (atBrace == -1 || atSemi < atBrace))
                {
                    i = atSemi + 1;
                    continue;
                }

                if (atBrace == -1) break;

                int depth = 1;
                int j = atBrace + 1;
                while (j < n && depth > 0)
                {
                    if (css[j] == '{') depth++;
                    else if (css[j] == '}') depth--;
                    j++;
                }

                i = j;
                continue;
            }

            int brace = css.IndexOf('{', i);
            if (brace == -1) break;

            string selectorGroup = css[i..brace];
            int close = css.IndexOf('}', brace + 1);
            if (close == -1) break;

            Dictionary<string, string> declarations = ParseDeclarations(css[(brace + 1)..close]);

            foreach (string selector in selectorGroup.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string key = Normalize(selector);
                if (!rules.TryGetValue(key, out Dictionary<string, string>? existing))
                {
                    existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    rules[key] = existing;
                }

                foreach ((string prop, string val) in declarations)
                {
                    existing[prop] = val;
                }
            }

            i = close + 1;
        }

        return rules;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseMediaRules(string css, string mediaCondition)
    {
        var combined = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        int i = 0;
        int n = css.Length;

        while (i < n)
        {
            int atIndex = css.IndexOf("@media", i, StringComparison.OrdinalIgnoreCase);
            if (atIndex == -1) break;

            int openBrace = css.IndexOf('{', atIndex);
            if (openBrace == -1) break;

            string header = Normalize(css[atIndex..openBrace]);

            int depth = 1;
            int j = openBrace + 1;
            while (j < n && depth > 0)
            {
                if (css[j] == '{') depth++;
                else if (css[j] == '}') depth--;
                j++;
            }

            if (header.Contains(mediaCondition, StringComparison.OrdinalIgnoreCase))
            {
                string block = css[(openBrace + 1)..(j - 1)];
                foreach ((string selector, Dictionary<string, string> decls) in ParseRules(block))
                {
                    if (!combined.TryGetValue(selector, out Dictionary<string, string>? existing))
                    {
                        existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        combined[selector] = existing;
                    }

                    foreach ((string prop, string val) in decls)
                    {
                        existing[prop] = val;
                    }
                }
            }

            i = j;
        }

        return combined;
    }

    [Fact]
    public void Should_AllowExpandedSidebarRowsAndLabelsToWrap_When_DesktopExpanded()
    {
        Dictionary<string, Dictionary<string, string>> rules = ParseRules(ReadAdminCss());

        Assert.Equal("0", rules[".sidebar-scroll"]["min-height"]);

        foreach (string rowSelector in new[] { ".brand", ".section-label", ".nav-item", ".side-user" })
        {
            Assert.True(rules.ContainsKey(rowSelector), $"Missing CSS rule for {rowSelector}");
            if (rules[rowSelector].TryGetValue("white-space", out string? whiteSpace))
            {
                Assert.NotEqual("nowrap", whiteSpace);
            }
        }

        Dictionary<string, string> label = rules[".label"];
        Assert.Equal("1 1 auto", label["flex"]);
        Assert.Equal("0", label["min-width"]);
        Assert.Equal("1", label["opacity"]);
        Assert.Equal("none", label["max-width"]);
        Assert.Equal("visible", label["overflow"]);
        Assert.Equal("normal", label["white-space"]);
        Assert.Equal("anywhere", label["overflow-wrap"]);
        Assert.NotEqual("190px", label["max-width"]);
    }

    [Fact]
    public void Should_ScopeSingleLineClippingToCollapsedRail_When_DesktopCollapsed()
    {
        Dictionary<string, Dictionary<string, string>> rules = ParseRules(ReadAdminCss());

        Dictionary<string, string> collapsedLabel = rules["body.collapsed .label"];
        Assert.Equal("0", collapsedLabel["opacity"]);
        Assert.Equal("0 0 0", collapsedLabel["flex"]);
        Assert.Equal("0", collapsedLabel["max-width"]);
        Assert.Equal("hidden", collapsedLabel["overflow"]);
        Assert.Equal("nowrap", collapsedLabel["white-space"]);

        Dictionary<string, string> collapsedSection = rules["body.collapsed .section-label"];
        Assert.Equal("nowrap", collapsedSection["white-space"]);
        Assert.Equal("hidden", collapsedSection["overflow"]);
    }

    [Fact]
    public void Should_RestoreWrappingLabelsInMobileDrawer_When_ViewportAtOrBelow768px()
    {
        Dictionary<string, Dictionary<string, string>> mobileRules =
            ParseMediaRules(ReadAdminCss(), "(max-width: 768px)");

        foreach (string selector in new[] { "body.collapsed .label", "body.sidebar-open .label" })
        {
            Assert.True(mobileRules.ContainsKey(selector), $"Missing mobile CSS rule for {selector}");
            Dictionary<string, string> decls = mobileRules[selector];
            Assert.Equal("1", decls["opacity"]);
            Assert.Equal("1 1 auto", decls["flex"]);
            Assert.Equal("none", decls["max-width"]);
            Assert.Equal("visible", decls["overflow"]);
            Assert.Equal("normal", decls["white-space"]);
        }

        Dictionary<string, string> mobileSection = mobileRules["body.collapsed .section-label"];
        Assert.Equal("normal", mobileSection["white-space"]);
        Assert.Equal("visible", mobileSection["overflow"]);
    }
}
