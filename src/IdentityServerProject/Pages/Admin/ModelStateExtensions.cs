using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace IdentityServerProject.Pages.Admin;

public static class ModelStateExtensions
{
    public static void AddErrors(
        this ModelStateDictionary modelState,
        IReadOnlyDictionary<string, string[]> errors,
        string? keyPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        ArgumentNullException.ThrowIfNull(errors);

        foreach ((string field, string[] messages) in errors)
        {
            string key = string.IsNullOrEmpty(keyPrefix) ||
                         string.IsNullOrEmpty(field) ||
                         field.StartsWith(keyPrefix, StringComparison.Ordinal)
                ? field
                : $"{keyPrefix}{field}";

            foreach (string message in messages)
                modelState.AddModelError(key, message);
        }
    }
}
