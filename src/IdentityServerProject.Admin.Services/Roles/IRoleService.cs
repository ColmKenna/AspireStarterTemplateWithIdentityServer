using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Services.Roles;

public sealed class RoleCreateResult
{
    public bool Success { get; init; }
    public RoleId? RoleId { get; init; }
    public string? ErrorMessage { get; init; }

    public static RoleCreateResult Succeeded(RoleId roleId) => new() { Success = true, RoleId = roleId };

    public static RoleCreateResult Failed(string errorMessage) =>
        new() { Success = false, ErrorMessage = errorMessage };
}

public interface IRoleService
{
    Task<ListResult<RoleListItem>> GetRolesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default);

    Task<RoleDetailsModel?> GetRoleAsync(
        RoleId roleId, CancellationToken cancellationToken = default);

    Task<RoleCreateResult> CreateRoleAsync(
        RoleCreateInputModel input, CancellationToken cancellationToken = default);

    Task<AdminMutationResult> DeleteRoleAsync(
        RoleId roleId, CancellationToken cancellationToken = default);
}