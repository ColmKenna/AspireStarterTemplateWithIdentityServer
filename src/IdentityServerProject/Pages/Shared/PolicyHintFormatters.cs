using Microsoft.AspNetCore.Identity;

namespace IdentityServerProject.Pages.Shared;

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
        List<string> characterClasses = CollectCharacterClasses(policy);
        List<string> clauses = [];

        if (policy.RequiredLength > 0)
            clauses.Add(FormatLengthClause(policy.RequiredLength));

        if (characterClasses.Count > 0)
            AddRequirementClause(clauses, "including", JoinList(characterClasses));

        if (policy.RequiredUniqueChars > 1)
            AddRequirementClause(
                clauses,
                "with",
                FormattableString.Invariant($"at least {policy.RequiredUniqueChars} unique characters"));

        return clauses.Count == 0
            ? "No specific complexity requirements."
            : $"{string.Join(", ", clauses)}.";
    }

    private static List<string> CollectCharacterClasses(PasswordOptions policy)
    {
        List<string> classes = [];
        if (policy.RequireUppercase)
            classes.Add("an uppercase letter");
        if (policy.RequireLowercase)
            classes.Add("a lowercase letter");
        if (policy.RequireDigit)
            classes.Add("a number");
        if (policy.RequireNonAlphanumeric)
            classes.Add("a symbol");
        return classes;
    }

    private static string FormatLengthClause(int requiredLength) =>
        requiredLength == 1
            ? "At least 1 character"
            : FormattableString.Invariant($"At least {requiredLength} characters");

    private static void AddRequirementClause(List<string> clauses, string continuationPrefix, string requirement)
    {
        string prefix = clauses.Count == 0 ? "Must include" : continuationPrefix;
        clauses.Add($"{prefix} {requirement}");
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
