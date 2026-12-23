using Duende.IdentityServer.Events;
using Duende.IdentityServer.Extensions;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Pages.Consent;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Device;

/// <summary>
///     Approves a sign-in on a device that has no browser, such as a TV or a command-line tool. The device
///     shows a code and the address of this page, and waits.
/// </summary>
public sealed class IndexModel(
    IDeviceFlowInteractionService interaction,
    IDeviceFlowCodeService codes,
    IEventService events,
    TimeProvider timeProvider) : PageModel
{
    public string UserCode { get; private set; } = string.Empty;
    public string? ErrorMessage { get; private set; }

    /// <summary>The application that is asking, once a code has been found.</summary>
    public string? ClientName { get; private set; }

    public IReadOnlyList<RequestedPermission> Permissions { get; private set; } = [];

    /// <summary>The user's answer, once they have given one.</summary>
    public bool? Approved { get; private set; }

    /// <param name="userCode">Also part of the link that a device can show as a QR code.</param>
    public async Task OnGetAsync(string? userCode)
    {
        UserCode = Normalize(userCode);
        if (UserCode.Length > 0) await FindRequestAsync();
    }

    public async Task OnPostAsync(string? userCode, bool approved, string[] scopes)
    {
        UserCode = Normalize(userCode);
        DeviceFlowAuthorizationRequest? request = await FindRequestAsync(scopes);
        if (request is null) return;

        string[] selectedScopes = RequestedPermission.SelectedScopes(Permissions);
        if (approved && selectedScopes.Length == 0)
        {
            ErrorMessage = "Choose at least one permission, or deny the request.";
            return;
        }

        ConsentResponse consent = approved
            ? new ConsentResponse { ScopesValuesConsented = selectedScopes }
            : new ConsentResponse { Error = InteractionError.AccessDenied };

        DeviceFlowInteractionResult result =
            await interaction.HandleRequestAsync(UserCode, consent, HttpContext.RequestAborted);
        if (result.IsError)
        {
            RejectCode();
            return;
        }

        Approved = approved;
        IEnumerable<string> requestedScopes = request.ValidatedResources.RawScopeValues;
        await events.RaiseAsync(
            approved
                ? new ConsentGrantedEvent(
                    User.GetSubjectId(), request.Client.ClientId, requestedScopes, selectedScopes, consent.RememberConsent)
                : new ConsentDeniedEvent(User.GetSubjectId(), request.Client.ClientId, requestedScopes),
            HttpContext.RequestAborted);
    }

    /// <summary>Devices often show the code in groups, so spaces and hyphens are ignored.</summary>
    private static string Normalize(string? userCode) =>
        (userCode ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty);

    private async Task<DeviceFlowAuthorizationRequest?> FindRequestAsync(string[]? selectedScopes = null)
    {
        DeviceFlowAuthorizationRequest? request = await IsDeviceWaitingAsync()
            ? await interaction.GetAuthorizationContextAsync(UserCode, HttpContext.RequestAborted)
            : null;
        if (request is null)
        {
            RejectCode();
            return null;
        }

        ClientName = request.Client.ClientName ?? request.Client.ClientId;
        Permissions = RequestedPermission.List(request.ValidatedResources, selectedScopes);
        return request;
    }

    /// <summary>
    ///     IdentityServer also finds codes that have expired or already have an answer. An expired code would
    ///     look as if it had worked, and a second answer would replace the first.
    /// </summary>
    private async Task<bool> IsDeviceWaitingAsync()
    {
        DeviceCode? code = await codes.FindByUserCodeAsync(UserCode, HttpContext.RequestAborted);
        return code is { IsAuthorized: false }
               && code.CreationTime.AddSeconds(code.Lifetime) > timeProvider.GetUtcNow().UtcDateTime;
    }

    private void RejectCode()
    {
        ClientName = null;
        ErrorMessage = "That code did not work. Check it, or get a new one from the device.";
    }
}
