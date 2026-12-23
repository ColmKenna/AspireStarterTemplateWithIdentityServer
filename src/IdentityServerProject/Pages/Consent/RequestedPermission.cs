using Duende.IdentityServer;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Validation;

namespace IdentityServerProject.Pages.Consent;

/// <summary>Something an application asks to use, as shown to the user who decides.</summary>
/// <param name="Scope">The scope exactly as requested, including any parameter.</param>
/// <param name="IsRequired">The user can't leave it out, only refuse the whole request.</param>
/// <param name="IsSelected">Granted if the user allows the request.</param>
public sealed record RequestedPermission(
    string Scope,
    string Name,
    string? Description,
    bool IsRequired,
    bool IsEmphasized,
    bool IsSelected)
{
    /// <param name="request">Only scopes in this request are listed, whatever is selected.</param>
    /// <param name="selectedScopes">The user's choice, or null to start with everything selected.</param>
    public static IReadOnlyList<RequestedPermission> List(
        ResourceValidationResult request, IReadOnlyCollection<string>? selectedScopes = null) =>
        request.ParsedScopes
            .Select(scope => Describe(scope, request.Resources))
            .Select(permission => permission with
            {
                IsSelected = permission.IsRequired || selectedScopes is null || selectedScopes.Contains(permission.Scope)
            })
            .ToList();

    public static string[] SelectedScopes(IEnumerable<RequestedPermission> permissions) =>
        permissions.Where(permission => permission.IsSelected).Select(permission => permission.Scope).ToArray();

    private static RequestedPermission Describe(ParsedScopeValue scope, Resources resources)
    {
        if (scope.ParsedName == IdentityServerConstants.StandardScopes.OfflineAccess)
            return new RequestedPermission(
                scope.RawValue, "Stay signed in", "It keeps its access while you are not using it.", false, false, false);

        if (resources.IdentityResources.FirstOrDefault(resource => resource.Name == scope.ParsedName) is { } identity)
            return new RequestedPermission(
                scope.RawValue, identity.DisplayName ?? identity.Name, identity.Description, identity.Required, identity.Emphasize, false);

        ApiScope api = resources.ApiScopes.First(resource => resource.Name == scope.ParsedName);
        return new RequestedPermission(
            scope.RawValue, api.DisplayName ?? api.Name, api.Description, api.Required, api.Emphasize, false);
    }
}
