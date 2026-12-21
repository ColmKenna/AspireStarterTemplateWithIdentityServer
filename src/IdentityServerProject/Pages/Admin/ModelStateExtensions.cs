using IdentityServerProject.Services.Validation;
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

    public static string FieldKey(string prefix, string propertyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);
        return string.IsNullOrWhiteSpace(prefix) ? propertyName : $"{prefix}.{propertyName}";
    }

    public static void AddFieldError(
        this ModelStateDictionary modelState,
        string prefix,
        string propertyName,
        string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(modelState);
        modelState.AddModelError(FieldKey(prefix, propertyName), errorMessage);
    }

    public static bool TryValidateClaimType(
        this ModelStateDictionary modelState,
        string? rawClaimType,
        out ClaimType claimType,
        string key = "Claim.ClaimType")
    {
        ArgumentNullException.ThrowIfNull(modelState);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        claimType = ClaimType.Create(rawClaimType);
        if (claimType.IsValid)
            return true;

        if (modelState[key]?.Errors.Count is null or 0)
        {
            modelState.AddModelError(key,
                claimType.IsEmpty
                    ? "Claim type is required."
                    : $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.");
        }

        return false;
    }
}
