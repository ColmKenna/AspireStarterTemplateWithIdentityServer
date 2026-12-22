using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.IdentityResources;

public sealed class IdentityResourceEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IConfigurationStoreCacheInvalidator cacheInvalidator) : IIdentityResourceEditorService
{
    private const string OpenIdClaimType = "openid";
    private readonly CategoryAuditHelper _audit = new(auditWriter, AuditCategory.IdentityResource);
    private readonly IConfigurationStoreCacheInvalidator _cacheInvalidator = cacheInvalidator;
    private readonly ConfigurationDbContext _configurationDbContext = configurationDbContext;

    public async Task<IdentityResourceEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        IdentityResource? entity = await LoadIdentityResourceAsync(name.Value, true, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(CreateIdentityResourceCommand command,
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
        CreateIdentityResourceCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        string targetName = command.DisplayName ?? name;

        if (await ScopeResourceWorkflowHelper.ValidateCreateNameAsync(
                _audit, name, targetName, "Resource", cancellationToken) is { } validationFailure)
            return validationFailure;

        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
        {
            string message = $"'{name.Trim()}' is a protected identity resource name and cannot be created here.";
            return await _audit.AuditDeniedAsync(AuditAction.Create, AuditReasonCode.ProtectedResource, name, targetName,
                message, AdminMutationResult.DeniedResult(string.Empty, message), cancellationToken);
        }

        if (await ScopeResourceWorkflowHelper.CheckCreateNameCollisionAsync(
                _configurationDbContext, _audit, name, targetName,
                checkIdentityResourcesFirst: true,
                "An API scope with this name already exists.",
                cancellationToken) is { } collisionFailure)
            return collisionFailure;

        var newResource = new IdentityResource
        {
            Name = name,
            DisplayName = command.DisplayName,
            Description = command.Description,
            Enabled = command.Enabled,
            Required = command.Required,
            Emphasize = command.Emphasize,
            ShowInDiscoveryDocument = command.ShowInDiscoveryDocument,
            UserClaims = command.UserClaims?.Select(c => new IdentityResourceClaim { Type = c }).ToList() ?? []
        };

        _configurationDbContext.IdentityResources.Add(newResource);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.Create, name, targetName,
            $"Created Identity Resource '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    public Task<IdentityResourceEditResult> UpdateBasicsAsync(UpdateIdentityResourceBasicsCommand command,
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

    private async Task<IdentityResourceEditResult> UpdateBasicsCoreAsync(
        UpdateIdentityResourceBasicsCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.Name.Value ?? string.Empty;
        string targetName = command.DisplayName ?? name;

        IdentityResource? entity = await _configurationDbContext.IdentityResources
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

        if (entity is null)
            return await _audit.AuditDeniedAsync(AuditAction.Update, AuditReasonCode.NotFound, name, name,
                $"Identity Resource '{name}' was not found.", IdentityResourceEditResult.NotFound, cancellationToken);

        if (BuiltInIdentityResourcePolicy.IsProtected(entity))
        {
            string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
            return await _audit.AuditDeniedAsync(AuditAction.Update, AuditReasonCode.ProtectedResource, name, targetName,
                message, IdentityResourceEditResult.Protected(message), cancellationToken);
        }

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
            $"Updated basic settings for Identity Resource '{name}'", cancellationToken);

        return IdentityResourceEditResult.Succeeded;
    }

    public Task<IdentityResourceEditResult> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            () => AddClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> AddClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        // "openid" is a scope, never a user claim. Rejecting it on any resource predates the
        // resource-identity guard below and is kept because it is still correct — the two rules
        // are independent, and this one catches a nonsense edit the other has no opinion on.
        if (string.Equals(claimType.Value, OpenIdClaimType, StringComparison.OrdinalIgnoreCase))
        {
            string message =
                $"The '{OpenIdClaimType}' claim is protected and cannot be added. It is a scope, not a user claim.";
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        IdentityResource? entity = await LoadIdentityResourceAsync(name, false, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, name, name,
                $"Identity Resource '{name}' was not found.", IdentityResourceEditResult.NotFound, cancellationToken);

        // Previously absent here while both sibling methods checked it. Without this, claims could
        // be added to a protected resource and then never removed, leaving it in exactly the state
        // the protection exists to prevent and with no recovery path in the UI.
        if (BuiltInIdentityResourcePolicy.IsProtected(entity))
        {
            string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
            return await _audit.AuditDeniedAsync(AuditAction.AddClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        if (entity.UserClaims.All(c => c.Type != claimType.Value))
        {
            entity.UserClaims.Add(new IdentityResourceClaim { Type = claimType.Value });
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _audit.AuditSucceededAsync(
                AuditAction.AddClaim, name, name,
                $"Added claim '{claimType}' to Identity Resource", cancellationToken);
        }

        return IdentityResourceEditResult.Succeeded;
    }

    public Task<IdentityResourceEditResult> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            () => RemoveClaimCoreAsync(name.Value, claimType, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> RemoveClaimCoreAsync(string name, ClaimType claimType,
        CancellationToken cancellationToken = default)
    {
        if (string.Equals(claimType.Value, OpenIdClaimType, StringComparison.OrdinalIgnoreCase))
        {
            string message = $"The '{OpenIdClaimType}' claim is protected and cannot be removed.";
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        IdentityResource? entity = await LoadIdentityResourceAsync(name, false, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                $"Identity Resource '{name}' was not found.", IdentityResourceEditResult.NotFound, cancellationToken);

        // Checked ahead of the resource-level guard so the operator gets the specific reason
        // ("openid needs sub") rather than the general one, and so the invariant still holds if a
        // deployment ever clears the protection flag on a resource that has one.
        if (BuiltInIdentityResourcePolicy.IsInvariantClaim(entity.Name, claimType))
        {
            string message = BuiltInIdentityResourcePolicy.InvariantClaimMessage(entity.Name, claimType);
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        if (BuiltInIdentityResourcePolicy.IsProtected(entity))
        {
            string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        IdentityResourceClaim? claim = entity.UserClaims.FirstOrDefault(c => c.Type == claimType);
        if (claim is null)
            return await _audit.AuditDeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                $"Claim '{claimType}' was not found on Identity Resource '{name}'.",
                IdentityResourceEditResult.NotFound, cancellationToken);

        entity.UserClaims.Remove(claim);
        await _configurationDbContext.SaveChangesAsync(cancellationToken);

        await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

        await _audit.AuditSucceededAsync(
            AuditAction.RemoveClaim, name, name,
            $"Removed claim '{claimType}' from Identity Resource", cancellationToken);

        return IdentityResourceEditResult.Succeeded;
    }

    private async Task<IdentityResource?> LoadIdentityResourceAsync(string name, bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<IdentityResource> query = _configurationDbContext.IdentityResources
            .Include(r => r.UserClaims)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(r => r.Name == name, cancellationToken);
    }

    private static IdentityResourceEditorModel MapToEditorModel(IdentityResource entity)
    {
        return new IdentityResourceEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            UserClaims = entity.UserClaims.Select(c => c.Type).Order().ToList(),
            IsProtected = BuiltInIdentityResourcePolicy.IsProtected(entity)
        };
    }
}