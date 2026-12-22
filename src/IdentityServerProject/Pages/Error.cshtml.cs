using System.Diagnostics;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages;

[AllowAnonymous]
[IgnoreAntiforgeryToken]
[ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class ErrorModel(
    IIdentityServerInteractionService interaction,
    IHostEnvironment environment) : PageModel
{
    public string? RequestId { get; set; }
    public bool ShowRequestId => !string.IsNullOrEmpty(RequestId);
    public int? ErrorStatusCode { get; set; }

    /// <summary>Set when IdentityServer refused a sign-in request, for example <c>invalid_scope</c>.</summary>
    public string? SignInErrorCode { get; private set; }

    /// <summary>Set only in Development, because it can describe how this site is set up.</summary>
    public string? SignInErrorReason { get; private set; }

    /// <param name="errorId">Added to the address by IdentityServer when it refuses a sign-in request.</param>
    public async Task OnGetAsync(string? errorId)
    {
        RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier;

        IStatusCodeReExecuteFeature? statusCodeReExecuteFeature =
            HttpContext.Features.Get<IStatusCodeReExecuteFeature>();
        if (statusCodeReExecuteFeature is not null) ErrorStatusCode = HttpContext.Response.StatusCode;

        if (string.IsNullOrEmpty(errorId)) return;

        ErrorMessage? signInError = await interaction.GetErrorContextAsync(errorId, HttpContext.RequestAborted);
        if (signInError is null) return;

        SignInErrorCode = signInError.Error;
        if (environment.IsDevelopment()) SignInErrorReason = signInError.ErrorDescription;

        // Identifies the refused request in the traces, rather than the request for this page.
        RequestId = signInError.ActivityId ?? signInError.RequestId ?? RequestId;
    }
}
