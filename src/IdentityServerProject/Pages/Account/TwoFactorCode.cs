namespace IdentityServerProject.Pages.Account;

/// <summary>Tells apart the two kinds of code that one input accepts.</summary>
internal static class TwoFactorCode
{
    /// <summary>Accepts six digits. Authenticator apps show them in groups, so spaces and hyphens are ignored.</summary>
    public static bool TryParseAuthenticatorCode(string input, out string code)
    {
        code = input.Replace(" ", string.Empty).Replace("-", string.Empty);
        return code.Length == 6 && code.All(char.IsAsciiDigit);
    }

    /// <summary>Recovery codes are generated in upper case and compared exactly.</summary>
    public static string NormalizeRecoveryCode(string input) =>
        input.Replace(" ", string.Empty).ToUpperInvariant();
}
