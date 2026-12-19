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
    private readonly IAuditWriter _auditWriter = auditWriter;
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public Task<AdminMutationResult> CreateAsync(CreateApiScopeCommand command,
        CancellationToken cancellationToken = default) =>
        CreateAsync(command.Name.Value, command.DisplayName, command.Description, cancellationToken);

    public Task<bool> UpdateBasicsAsync(UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default) =>
        UpdateBasicsAsync(command.Name.Value, command.DisplayName, command.Description, command.Enabled,
            command.Required,
            command.Emphasize, command.ShowInDiscoveryDocument, cancellationToken);

    public async Task<ApiScopeEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name.Value, asNoTracking: true, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(
        string name,
        string? displayName,
        string? description,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Create,
            name ?? string.Empty,
            displayName ?? name ?? string.Empty,
            () => CreateCoreAsync(name ?? string.Empty, displayName, description, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> CreateCoreAsync(
        string name,
        string? displayName,
        string? description,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return await DenyMissingNameAsync(name, displayName, cancellationToken);

        if (!ScopeValidationHelper.IsValidScopeName(name))
            return await DenyInvalidNameAsync(name, displayName, cancellationToken);

        bool scopeNameIsInUse = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .AnyAsync(s => s.Name == name, cancellationToken);

        if (scopeNameIsInUse)
            return await DenyNameCollisionAsync(name, displayName, "A scope with this name already exists.",
                cancellationToken);

        bool identityResourceNameIsInUse = await _configurationDbContext.IdentityResources
            .AsNoTracking()
            .AnyAsync(r => r.Name == name, cancellationToken);

        if (identityResourceNameIsInUse)
            return await DenyNameCollisionAsync(name, displayName,
                "An identity resource with this name already exists.", cancellationToken);

        try
        {
            var newScope = new ApiScope
            {
                Name = name,
                DisplayName = displayName,
                Description = description,
                Enabled = true
            };

            _configurationDbContext.ApiScopes.Add(newScope);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiScope, AuditAction.Create, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, displayName ?? name,
                Details: $"Created API Scope '{name}'"), cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Create, name, displayName ?? name, ex, cancellationToken);
            throw;
        }
    }

    private async Task<AdminMutationResult> DenyMissingNameAsync(
        string name,
        string? displayName,
        CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
            "Scope name is required.", cancellationToken);
        return AdminMutationResult.ValidationFailure(string.Empty, "Scope name is required.");
    }

    private async Task<AdminMutationResult> DenyInvalidNameAsync(
        string name,
        string? displayName,
        CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
            "Scope name contains invalid characters. Spaces are not allowed.", cancellationToken);
        return AdminMutationResult.ValidationFailure(string.Empty,
            "Scope name contains invalid characters. Spaces are not allowed.");
    }

    public Task<bool> UpdateBasicsAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.Update,
            name ?? string.Empty,
            displayName ?? name ?? string.Empty,
            () => UpdateBasicsCoreAsync(name ?? string.Empty, displayName, description, enabled, required, emphasize,
                showInDiscoveryDocument, cancellationToken),
            cancellationToken);

    private async Task<bool> UpdateBasicsCoreAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await _configurationDbContext.ApiScopes
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.Update, name, cancellationToken);

        try
        {
            entity.DisplayName = displayName;
            entity.Description = description;
            entity.Enabled = enabled;
            entity.Required = required;
            entity.Emphasize = emphasize;
            entity.ShowInDiscoveryDocument = showInDiscoveryDocument;

            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiScope, AuditAction.Update, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, displayName ?? name,
                Details: $"Updated basic settings for API Scope '{name}'"), cancellationToken);

            return true;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.Update, name, displayName ?? name, ex, cancellationToken);
            throw;
        }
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
            return await DenyInvalidClaimTypeAsync(name, cancellationToken);

        ApiScope? entity = await LoadScopeAsync(name, asNoTracking: false, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.AddClaim, name, cancellationToken);

        // Adding a claim the scope already has is a successful no-op, with no audit entry.
        if (entity.UserClaims.Any(c => c.Type == claimType.Value))
            return true;

        try
        {
            entity.UserClaims.Add(new ApiScopeClaim { Type = claimType.Value });
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiScope, AuditAction.AddClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, name,
                Details: $"Added claim '{claimType}' to API Scope '{name}'"), cancellationToken);

            return true;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.AddClaim, name, name, ex, cancellationToken);
            throw;
        }
    }

    private async Task<bool> DenyInvalidClaimTypeAsync(string name, CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
            "Claim type is required and must not exceed the maximum length.", cancellationToken);
        return false;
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
            return await DenyClaimNotFoundAsync(name, claimType, cancellationToken);

        try
        {
            entity.UserClaims.Remove(claim);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiScope, AuditAction.RemoveClaim, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, name,
                Details: $"Removed claim '{claimType}' from API Scope '{name}'"), cancellationToken);

            return true;
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.RemoveClaim, name, name, ex, cancellationToken);
            throw;
        }
    }

    private async Task<bool> DenyClaimNotFoundAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
            $"API Scope '{name}' or claim '{claimType}' was not found.", cancellationToken);
        return false;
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
            Claims = entity.UserClaims.Select(c => c.Type).OrderBy(c => c).ToList()
        };
    }

    private async Task<AdminMutationResult> DenyNameCollisionAsync(
        string name,
        string? displayName,
        string message,
        CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.NameCollision, name, displayName ?? name,
            message, cancellationToken);
        return AdminMutationResult.ConflictResult(string.Empty, message);
    }

    private async Task<bool> HandleScopeNotFoundAsync(AuditAction action, string name,
        CancellationToken cancellationToken)
    {
        await _audit.AuditDeniedAsync(action, AuditReasonCode.NotFound, name, name,
            $"API Scope '{name}' was not found.", cancellationToken);
        return false;
    }
}