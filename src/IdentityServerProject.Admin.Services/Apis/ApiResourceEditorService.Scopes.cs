using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace IdentityServerProject.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> AttachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.AttachScope,
            name.Value,
            name.Value,
            () => AttachScopeCoreAsync(name.Value, scopeName, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> AttachScopeCoreAsync(string name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        name = TrimOrEmpty(name);
        string scopeNameStr = TrimOrEmpty(scopeName.Value);

        ValidationErrorDictionary errors = ValidateAttachScopeInput(name, scopeNameStr);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.ValidationFailed, name, name,
                "Scope attachment validation failed.",
                AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        ApiResource? entity = await LoadTrackedResourceWithScopeAsync(name, scopeNameStr, cancellationToken);
        if (entity is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        bool scopeExists = await _configurationDbContext.ApiScopes
            .AsNoTracking()
            .AnyAsync(s => s.Name == scopeNameStr, cancellationToken);
        if (!scopeExists)
            return await _audit.AuditDeniedAsync(
                AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Scope '{scopeNameStr}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        if (entity.Scopes.Any(s => s.Scope == scopeNameStr))
            return AdminMutationResult.Success();

        try
        {
            entity.Scopes.Add(new ApiResourceScope { Scope = scopeNameStr });
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiResource, AuditAction.AttachScope, AuditOutcome.Succeeded,
                AuditReasonCode.Succeeded,
                name, name,
                Details: $"Attached scope '{scopeNameStr}' to API Resource"), cancellationToken);
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.AttachScope, name, name, ex, cancellationToken);
            throw;
        }

        return AdminMutationResult.Success();
    }

    public Task<AdminMutationResult> CreateScopeAsync(
        CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.CreateScope,
            command?.ResourceName.Value ?? string.Empty,
            command?.ResourceName.Value ?? string.Empty,
            () => CreateScopeCoreAsync(command!, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> CreateScopeCoreAsync(CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = TrimOrEmpty(command.ResourceName.Value);
        string scopeName = TrimOrEmpty(command.ScopeName);
        string? scopeDisplayName = NormalizeNullableString(command.DisplayName);

        ValidationErrorDictionary errors = ValidateCreateScopeInput(name, scopeName, scopeDisplayName);
        if (errors.HasErrors)
            return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.ValidationFailed,
                name, name, "Scope creation validation failed.", AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        // Perform creation of global ApiScope and attachment to ApiResource in a single atomic transaction
        return await _configurationDbContext.ExecuteInTransactionAsync(async (transaction, ct) =>
        {
            ApiResource? entity = await LoadTrackedResourceAsync(name, ct);
            if (entity is null)
            {
                await transaction.RollbackAsync(ct);
                return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NotFound,
                    name, name, $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), ct);
            }

            bool scopeCollision = await _configurationDbContext.ApiScopes.AsNoTracking()
                .AnyAsync(s => s.Name == scopeName, ct);
            bool identityResourceCollision = await _configurationDbContext.IdentityResources.AsNoTracking()
                .AnyAsync(r => r.Name == scopeName, ct);
            if (scopeCollision || identityResourceCollision)
            {
                string conflictMessage = $"A scope or identity resource named '{scopeName}' already exists.";
                await transaction.RollbackAsync(ct);
                return await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision,
                    name, name, conflictMessage,
                    AdminMutationResult.ConflictResult("CreateScope.ScopeName", conflictMessage), ct);
            }

            return await PersistCreatedScopeAsync(transaction, entity, name, scopeName, scopeDisplayName, ct);
        }, cancellationToken: cancellationToken);
    }

    public Task<AdminMutationResult> DetachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default) =>
        _audit.ExecuteAuditedAsync(
            AuditAction.DetachScope,
            name.Value,
            name.Value,
            () => DetachScopeCoreAsync(name.Value, scopeName, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> DetachScopeCoreAsync(string name, ScopeName scopeName,
        CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        string scopeNameStr = scopeName.Value?.Trim() ?? string.Empty;

        ApiResource? entity = await LoadTrackedResourceWithScopeAsync(name, scopeNameStr, cancellationToken);
        ApiResourceScope? scope = entity?.Scopes.FirstOrDefault(s => s.Scope == scopeNameStr);
        if (entity is null || scope is null)
            return await _audit.AuditDeniedAsync(
                AuditAction.DetachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' or scope '{scopeNameStr}' was not found.",
                AdminMutationResult.NotFoundResult(),
                cancellationToken);

        try
        {
            entity.Scopes.Remove(scope);
            await _configurationDbContext.SaveChangesAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiResource, AuditAction.DetachScope, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, name,
                Details: $"Detached scope '{scopeNameStr}' from API Resource"), cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (Exception ex)
        {
            await _audit.AuditFailedAsync(AuditAction.DetachScope, name, name, ex, cancellationToken);
            throw;
        }
    }

    private async Task<AdminMutationResult> PersistCreatedScopeAsync(
        IDbContextTransaction transaction,
        ApiResource entity,
        string resourceName,
        string scopeName,
        string? scopeDisplayName,
        CancellationToken cancellationToken)
    {
        try
        {
            _configurationDbContext.ApiScopes.Add(CreateApiScopeEntity(scopeName, scopeDisplayName));

            entity.Scopes ??= [];
            entity.Scopes.Add(new ApiResourceScope { Scope = scopeName });

            await _configurationDbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            await _cacheInvalidator.InvalidateResourcesAsync(cancellationToken);

            await _auditWriter.WriteAsync(new AdminAuditEvent(
                AuditCategory.ApiResource, AuditAction.CreateScope, AuditOutcome.Succeeded,
                AuditReasonCode.Succeeded,
                resourceName, resourceName,
                Details: $"Created and attached new scope '{scopeName}' to API Resource"), cancellationToken);

            return AdminMutationResult.Success();
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            await transaction.RollbackAsync(cancellationToken);
            string conflictMessage = $"A scope or identity resource named '{scopeName}' already exists.";
            await _audit.AuditDeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision,
                resourceName, resourceName, conflictMessage, cancellationToken);
            return AdminMutationResult.ConflictResult("CreateScope.ScopeName", conflictMessage);
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(cancellationToken);
            await _audit.AuditFailedAsync(AuditAction.CreateScope, resourceName, resourceName, ex, cancellationToken);
            throw;
        }
    }

    private static ValidationErrorDictionary ValidateAttachScopeInput(string resourceName, string scopeName)
    {
        var errors = new ValidationErrorDictionary();
        AddIdentifierError(errors, "Name", "API Resource", resourceName);
        AddIdentifierError(errors, "AttachScope.ScopeName", "Scope", scopeName);
        return errors;
    }

    private static ValidationErrorDictionary ValidateCreateScopeInput(
        string resourceName,
        string scopeName,
        string? scopeDisplayName)
    {
        var errors = new ValidationErrorDictionary();

        AddIdentifierError(errors, "Name", "API Resource", resourceName);

        if (string.IsNullOrWhiteSpace(scopeName))
            errors.AddError("CreateScope.ScopeName", "Scope name is required.");
        else if (!ScopeValidationHelper.IsValidScopeName(scopeName))
            errors.AddError("CreateScope.ScopeName", "Scope name contains invalid characters.");
        else if (scopeName.Length > ValidationConstants.MaxScopeNameLength)
            errors.AddError("CreateScope.ScopeName",
                $"Scope name cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");

        if (scopeDisplayName is not null && scopeDisplayName.Length > ValidationConstants.MaxDisplayNameLength)
            errors.AddError("CreateScope.ScopeDisplayName",
                $"Display name cannot exceed {ValidationConstants.MaxDisplayNameLength} characters.");

        return errors;
    }

    private static ApiScope CreateApiScopeEntity(string scopeName, string? scopeDisplayName) => new()
    {
        Name = scopeName,
        DisplayName = scopeDisplayName,
        Enabled = true
    };

    private static string TrimOrEmpty(string? value) => value?.Trim() ?? string.Empty;
}