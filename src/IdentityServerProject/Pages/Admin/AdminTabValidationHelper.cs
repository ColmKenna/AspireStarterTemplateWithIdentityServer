using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace IdentityServerProject.Pages.Admin;

public readonly record struct TabValidationRule<TTab>(TTab Tab, params string[] FieldPrefixes);

public static class AdminTabValidationHelper
{
    public static TTab ResolveActiveTab<TTab>(
        this ModelStateDictionary modelState,
        TTab defaultTab,
        params TabValidationRule<TTab>[] rules)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        ArgumentNullException.ThrowIfNull(rules);

        string[] errorKeys = modelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .Select(entry => entry.Key)
            .ToArray();

        if (errorKeys.Length == 0)
            return defaultTab;

        foreach (TabValidationRule<TTab> rule in rules)
        {
            if (rule.FieldPrefixes.Any(prefix => errorKeys.Any(key => MatchesPrefix(key, prefix))))
                return rule.Tab;
        }

        return defaultTab;
    }

    private static bool MatchesPrefix(string key, string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
            return false;

        if (prefix.EndsWith('.'))
            return key.StartsWith(prefix, StringComparison.Ordinal);

        return key.Equals(prefix, StringComparison.Ordinal)
            || key.StartsWith($"{prefix}.", StringComparison.Ordinal)
            || key.StartsWith($"{prefix}[", StringComparison.Ordinal);
    }
}
