using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace IdentityServerProject.Services.Clients;

public sealed partial class ClientCreateService
{
    private static void AddBasicFieldErrors(
        ValidationErrorDictionary errors, string? clientId, string? clientName, string? description)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            errors.AddError(nameof(ClientCreateInputModel.ClientId), "Client ID is required.");
        else if (clientId.Length > ValidationConstants.MaxClientIdLength)
            errors.AddError(nameof(ClientCreateInputModel.ClientId),
                $"Client ID cannot exceed {ValidationConstants.MaxClientIdLength} characters.");

        if (string.IsNullOrWhiteSpace(clientName))
            errors.AddError(nameof(ClientCreateInputModel.ClientName), "Client Name is required.");
        else if (clientName.Length > ValidationConstants.MaxNameLength)
            errors.AddError(nameof(ClientCreateInputModel.ClientName),
                $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters.");

        if (description is not null && description.Length > ValidationConstants.MaxDescriptionLength)
            errors.AddError(nameof(ClientCreateInputModel.Description),
                $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters.");
    }

    private static List<string> NormalizeAllowedScopes(IEnumerable<string>? allowedScopes) =>
        allowedScopes?
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    private async Task AddScopeErrorsAsync(
        List<string> scopes, ValidationErrorDictionary errors, CancellationToken cancellationToken)
    {
        if (scopes.Any(scope => scope.Length > ValidationConstants.MaxScopeNameLength))
        {
            errors.AddError(nameof(ClientCreateInputModel.AllowedScopes),
                $"Scopes cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");
            return;
        }

        if (scopes.Count == 0)
            return;

        HashSet<string> validSystemScopes = await FindExistingScopesAsync(scopes, cancellationToken);
        string? unknownScope = scopes.FirstOrDefault(scope => !validSystemScopes.Contains(scope));
        if (unknownScope is not null)
            errors.AddError(nameof(ClientCreateInputModel.AllowedScopes),
                $"Scope '{unknownScope}' is not a valid API scope or identity resource.");
    }

    private async Task<HashSet<string>> FindExistingScopesAsync(
        IReadOnlyList<string> lookupNames,
        CancellationToken cancellationToken)
    {
        if (lookupNames.Count == 0)
            return [with(StringComparer.Ordinal)];

        HashSet<string> existingScopes =
        [
            with(StringComparer.Ordinal),
            .. await _configurationDbContext.IdentityResources
                .AsNoTracking()
                .Where(i => lookupNames.Contains(i.Name))
                .Select(i => i.Name)
                .ToListAsync(cancellationToken)
        ];

        List<string> remainingScopes = lookupNames
            .Where(scope => !existingScopes.Contains(scope))
            .ToList();

        if (remainingScopes.Count > 0)
        {
            List<string> apiScopes = await _configurationDbContext.ApiScopes
                .AsNoTracking()
                .Where(a => remainingScopes.Contains(a.Name))
                .Select(a => a.Name)
                .ToListAsync(cancellationToken);

            existingScopes.UnionWith(apiScopes);
        }

        return existingScopes;
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException exception)
    {
        string message = exception.InnerException?.Message ?? exception.Message;
        bool isClientIdConstraint = message.Contains("IX_Clients_ClientId", StringComparison.OrdinalIgnoreCase)
                                    || message.Contains("Clients.ClientId", StringComparison.OrdinalIgnoreCase);

        return isClientIdConstraint && UniqueConstraintViolationDetector.IsUniqueConstraintViolation(exception);
    }
}