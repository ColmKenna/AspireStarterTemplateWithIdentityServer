using System.Text.RegularExpressions;

namespace IdentityServerProject.Services.Validation;

public static partial class ScopeValidationHelper
{
    // Allows alphanumeric, hyphen, dot, slash, and colon. Prevents spaces and most special characters.
    [GeneratedRegex(@"^[\w\-\.\/:]+$")]
    private static partial Regex ValidScopeNameRegex();

    public static bool IsValidScopeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        return ValidScopeNameRegex().IsMatch(name);
    }
}