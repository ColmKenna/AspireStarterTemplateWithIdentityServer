using System.Security.Claims;

namespace Sales.Modules.Shared;

/// <summary>
///     Shared authorization policy constants and scope checks for <c>Sales.Api</c> modules.
/// </summary>
public static class SalesAuthPolicies
{
    public const string ApiScopePolicy = "SalesApiScope";
    public const string AdminApiScopePolicy = "SalesAdminApiScope";
    public const string RequiredScope = "api";
    public const string SysAdminRole = "SysAdmin";

    public static bool HasRequiredScope(ClaimsPrincipal user) =>
        user.FindAll("scope").Any(claim =>
            claim.Value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(RequiredScope, StringComparer.Ordinal));
}
