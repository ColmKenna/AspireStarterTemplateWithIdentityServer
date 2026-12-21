using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> SetEnabledAsync(ScopeName name, bool enabled,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.SetEnabled,
            name.Value,
            name.Value,
            () => SetEnabledCoreAsync(name.Value, enabled, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> SetEnabledCoreAsync(string name, bool enabled,
        CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        ApiResource? entity =
            await _configurationDbContext.ApiResources.FirstOrDefaultAsync(r => r.Name == name, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.SetEnabled, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        try
        {
            entity.Enabled = enabled;
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.SetEnabled, name, name,
                $"Set API Resource enabled status to {enabled}", cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.SetEnabled, name, name, ex, cancellationToken);
            throw;
        }
    }

    public Task<AdminMutationResult> DeleteAsync(ScopeName name, CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Delete,
            name.Value,
            name.Value,
            () => DeleteCoreAsync(name.Value, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> DeleteCoreAsync(string name, CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        ApiResource? entity =
            await _configurationDbContext.ApiResources.FirstOrDefaultAsync(r => r.Name == name, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.Delete, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        try
        {
            _configurationDbContext.ApiResources.Remove(entity);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.Delete, name, name,
                $"Deleted API Resource '{name}'", cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Delete, name, name, ex, cancellationToken);
            throw;
        }
    }
}