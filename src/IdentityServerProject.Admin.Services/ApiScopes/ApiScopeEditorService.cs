using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.ApiScopes;

public sealed class ApiScopeEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IApiScopeEditorService
{
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.ApiScope);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public async Task<ApiScopeEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name.Value, asNoTracking: true, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(CreateApiScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        return _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            name,
            command.DisplayName ?? name,
            () => CreateCoreAsync(command, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> CreateCoreAsync(
        CreateApiScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        string targetName = command.DisplayName ?? name;

        if (await ScopeResourceWorkflowHelper.ValidateCreateNameAsync(
                _audit, name, targetName, "Scope", cancellationToken) is { } validationFailure)
            return validationFailure;

        if (await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
                _configurationDbContext, _audit, name, targetName,
                checkIdentityResourcesFirst: false,
                "A scope with this name already exists.",
                cancellationToken) is { } collisionFailure)
            return collisionFailure;

        var newScope = new ApiScope
        {
            Name = name,
            DisplayName = command.DisplayName,
            Description = command.Description,
            Enabled = true
        };

        _configurationDbContext.ApiScopes.Add(newScope);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Create, name, targetName,
            $"Created API Scope '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    public Task<bool> UpdateBasicsAsync(UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        return _audit.ExecuteAuditedAsync(
            AuditAction.Update,
            name,
            command.DisplayName ?? name,
            () => UpdateBasicsCoreAsync(command, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> UpdateBasicsCoreAsync(
        UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        string targetName = command.DisplayName ?? name;

        ApiScope? entity = await _configurationDbContext.ApiScopes
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.Update, name, cancellationToken);

        entity.DisplayName = command.DisplayName;
        entity.Description = command.Description;
        entity.Enabled = command.Enabled;
        entity.Required = command.Required;
        entity.Emphasize = command.Emphasize;
        entity.ShowInDiscoveryDocument = command.ShowInDiscoveryDocument;

        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Update, name, targetName,
            $"Updated basic settings for API Scope '{name}'", cancellationToken);

        return true;
    }

    public Task<bool> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            () => AddClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<bool> AddClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        if (!claimType.IsValid)
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                "Claim type is required and must not exceed the maximum length.", false, cancellationToken);

        ApiScope? entity = await LoadScopeAsync(name, asNoTracking: false, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.AddClaim, name, cancellationToken);

        // Adding a claim the scope already has is a successful no-op, with no audit entry.
        if (entity.UserClaims.Any(c => c.Type == claimType.Value))
            return true;

        entity.UserClaims.Add(new ApiScopeClaim { Type = claimType.Value });
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.AddClaim, name, name,
            $"Added claim '{claimType}' to API Scope '{name}'", cancellationToken);

        return true;
    }

    public Task<bool> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            () => RemoveClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<bool> RemoveClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name, asNoTracking: false, cancellationToken);
        ApiScopeClaim? claim = entity?.UserClaims.FirstOrDefault(c => c.Type == claimType.Value);
        if (entity is null || claim is null)
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                $"API Scope '{name}' or claim '{claimType}' was not found.", false, cancellationToken);

        entity.UserClaims.Remove(claim);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.RemoveClaim, name, name,
            $"Removed claim '{claimType}' from API Scope '{name}'", cancellationToken);

        return true;
    }

    private async Task<ApiScope?> LoadScopeAsync(string name, bool asNoTracking, CancellationToken cancellationToken)
    {
        IQueryable<ApiScope> query = _configurationDbContext.ApiScopes
            .Include(s => s.UserClaims)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
    }

    private static ApiScopeEditorModel MapToEditorModel(ApiScope entity)
    {
        return new ApiScopeEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            Claims = entity.UserClaims.Select(c => c.Type).Order().ToList()
        };
    }

    private Task<bool> HandleScopeNotFoundAsync(AuditAction action, string name,
        CancellationToken cancellationToken) =>
        _audit.AuditDeniedAsync(action, AuditReasonCode.NotFound, name, name,
            $"API Scope '{name}' was not found.", false, cancellationToken);
}