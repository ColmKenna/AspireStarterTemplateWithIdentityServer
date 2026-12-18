using Microsoft.AspNetCore.Identity;

namespace IdentityServerProject.Data;

public class ApplicationUser : IdentityUser
{
    public const int MaxNormalizedFullNameLength = 256;

    public string? FullName { get; set; }

    public string? NormalizedFullName { get; set; }

    public static string? NormalizeFullName(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            return null;

        string normalized = fullName.Trim().ToUpperInvariant();
        return normalized.Length <= MaxNormalizedFullNameLength
            ? normalized
            : normalized[..MaxNormalizedFullNameLength];
    }
}