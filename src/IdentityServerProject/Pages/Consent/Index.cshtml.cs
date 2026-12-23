using Duende.IdentityServer.Events;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Consent;

public sealed class IndexModel(
    IIdentityServerInteractionService interaction,
    IEventService events) : PageModel
{
    private readonly IEventService _events = events;
    private readonly IIdentityServerInteractionService _interaction = interaction;

    public string? ReturnUrl { get; set; }
    public string? ClientName { get; set; }
    public string? ErrorMessage { get; private set; }
    public IReadOnlyList<RequestedPermission> Permissions { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(string returnUrl)
    {
        AuthorizationRequest? request =
            await _interaction.GetAuthorizationContextAsync(returnUrl, HttpContext.RequestAborted);
        if (request is null) return RedirectToPage("/Error");

        ShowRequest(returnUrl, request, RequestedPermission.List(request.ValidatedResources));
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string returnUrl, bool consented, string[] scopes)
    {
        AuthorizationRequest? request =
            await _interaction.GetAuthorizationContextAsync(returnUrl, HttpContext.RequestAborted);
        if (request is null) return RedirectToPage("/Error");

        IReadOnlyList<RequestedPermission> permissions = RequestedPermission.List(request.ValidatedResources, scopes);
        string[] selectedScopes = RequestedPermission.SelectedScopes(permissions);
        if (consented && selectedScopes.Length == 0)
        {
            ShowRequest(returnUrl, request, permissions);
            ErrorMessage = "Choose at least one permission, or deny the request.";
            return Page();
        }

        ConsentResponse grantedConsent = consented
            ? new ConsentResponse
            {
                RememberConsent = true,
                ScopesValuesConsented = selectedScopes
            }
            : new ConsentResponse { Error = InteractionError.AccessDenied };

        await _interaction.GrantConsentAsync(request, grantedConsent, HttpContext.RequestAborted);

        string[] requestedScopes = request.ValidatedResources.ParsedScopes.Select(scope => scope.RawValue).ToArray();
        if (consented)
            await _events.RaiseAsync(
                new ConsentGrantedEvent(
                    User.GetSubjectId(),
                    request.Client.ClientId,
                    requestedScopes,
                    selectedScopes,
                    grantedConsent.RememberConsent),
                HttpContext.RequestAborted);
        else
            await _events.RaiseAsync(
                new ConsentDeniedEvent(User.GetSubjectId(), request.Client.ClientId, requestedScopes),
                HttpContext.RequestAborted);

        return Redirect(returnUrl);
    }

    private void ShowRequest(
        string returnUrl, AuthorizationRequest request, IReadOnlyList<RequestedPermission> permissions)
    {
        ReturnUrl = returnUrl;
        ClientName = request.Client.ClientName ?? request.Client.ClientId;
        Permissions = permissions;
    }
}