using IdentityServerProject.Services.Users;

namespace IdentityServerProject.Pages.Admin.Users;

internal static class UserUnlockMessages
{
    public const string Success = "User account has been unlocked successfully.";

    public static string FormatFailure(UserUnlockResult result) =>
        result.Errors.Count == 0
            ? "Unable to unlock the user account."
            : $"Unable to unlock the user account: {string.Join(" ", result.Errors)}";
}
