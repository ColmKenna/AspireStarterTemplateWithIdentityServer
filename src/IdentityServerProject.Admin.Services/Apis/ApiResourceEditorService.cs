using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Secrets;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService : IApiResourceEditorService
{
    private readonly CategoryAuditHelper _audit;
    private readonly IAuditWriter _auditWriter;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext;
    private readonly TimeProvider _timeProvider;

    public ApiResourceEditorService(
        ConfigurationDbContext configurationDbContext,
        IAuditWriter auditWriter,
        TimeProvider? timeProvider = null,
        IConfigurationStoreCacheInvalidator? cacheInvalidator = null)
    {
        _configurationDbContext = configurationDbContext;
        _auditWriter = auditWriter;
        _audit = new CategoryAuditHelper(auditWriter, AuditCategory.ApiResource);
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cacheInvalidator = cacheInvalidator ?? NoOpConfigurationStoreCacheInvalidator.Instance;
    }

    public Task<List<string>> GetAllApiScopeNamesAsync(CancellationToken cancellationToken = default) =>
        _configurationDbContext.ApiScopes
            .AsNoTracking()
            .OrderBy(s => s.Name)
            .Select(s => s.Name)
            .ToListAsync(cancellationToken);

    private async Task<ApiResource?> LoadResourceAsync(string name, bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<ApiResource> query = _configurationDbContext.ApiResources
            .AsSplitQuery()
            .Include(r => r.Secrets)
            .Include(r => r.Scopes)
            .Include(r => r.UserClaims)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(r => r.Name == name, cancellationToken);
    }

    private Task<ApiResource?> LoadTrackedResourceAsync(string name, CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithSecretAsync(string name, int secretId,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.Secrets.Where(s => s.Id == secretId))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithScopeAsync(string name, string scopeName,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.Scopes.Where(s => s.Scope == scopeName))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private Task<ApiResource?> LoadTrackedResourceWithClaimAsync(string name, string claimType,
        CancellationToken cancellationToken) =>
        _configurationDbContext.ApiResources
            .Include(r => r.UserClaims.Where(c => c.Type == claimType))
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

    private static ApiResourceEditorModel MapToEditorModel(ApiResource entity)
    {
        return new ApiResourceEditorModel
        {
            IsNew = false,
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Secrets = entity.Secrets
                .OrderByDescending(s => s.Created)
                .Select(s => new ApiResourceSecretItem
                {
                    Id = s.Id,
                    Description = s.Description,
                    Type = s.Type.ParseSecretType(),
                    Expiration = s.Expiration,
                    Created = s.Created
                })
                .ToList(),
            Scopes = entity.Scopes.Select(s => s.Scope).OrderBy(s => s).ToList(),
            Claims = entity.UserClaims.Select(c => c.Type).OrderBy(c => c).ToList()
        };
    }

    private Task AuditSucceededAsync(AuditAction action, string targetId, string targetName, string details,
        CancellationToken cancellationToken)
        => _auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.ApiResource, action, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            targetId, targetName, Details: details), cancellationToken);

    private async Task<AdminMutationResult> DenyResourceNotFoundAsync(AuditAction action, string name, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(action, AuditReasonCode.NotFound, name, name,
            $"API Resource '{name}' was not found.", cancellationToken);
        return AdminMutationResult.NotFoundResult();
    }
}