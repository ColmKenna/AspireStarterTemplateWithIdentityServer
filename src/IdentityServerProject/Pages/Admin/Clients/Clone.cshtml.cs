using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.Clients;

public sealed class CloneModel(
    IClientCreateService clientCreateService,
    IClientOverviewService clientOverviewService,
    ISecretRevealService secretRevealService) : PageModel
{
    private readonly IClientCreateService _clientCreateService = clientCreateService;
    private readonly IClientOverviewService _clientOverviewService = clientOverviewService;
    private readonly ISecretRevealService _secretRevealService = secretRevealService;

    [BindProperty(SupportsGet = true)] public string SourceClientId { get; set; } = string.Empty;

    public string SourceClientName { get; set; } = string.Empty;

    [BindProperty] public ClientCreateInputModel Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(SourceClientId))
            return RedirectToPage("./Index");

        ClientBasicsModel? sourceClient = await LoadSourceClientAsync(cancellationToken);
        if (sourceClient is null)
            return NotFound();

        Input.ClientId = $"{SourceClientId}-clone";
        Input.ClientName = $"{SourceClientName} (Clone)";
        Input.Description = sourceClient.Description;

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(SourceClientId))
            return RedirectToPage("./Index");

        ModelState.Remove("Input.SelectedPreset");

        if (!ModelState.IsValid)
            return await RedisplayWithSourceClientAsync(cancellationToken);

        ClientCreateResult result =
            await _clientCreateService.CloneClientAsync(SourceClientId, Input, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Success)
            return await RedisplayWithSourceClientAsync(cancellationToken, () => AddCloneErrors(result));

        if (await _secretRevealService.IssueHandleAsync(
                SecretRevealPurpose.ClientCreated,
                result.ClientId!,
                result.PlaintextSecret,
                cancellationToken) is { } handle)
            TempData["SecretRevealHandle"] = handle;

        return RedirectToPage("./Create", new { clientId = result.ClientId });
    }

    private async Task<IActionResult> RedisplayWithSourceClientAsync(
        CancellationToken cancellationToken,
        Action? onSourceLoaded = null)
    {
        ClientBasicsModel? sourceClient = await LoadSourceClientAsync(cancellationToken);
        if (sourceClient is null)
            return NotFound();

        onSourceLoaded?.Invoke();
        return Page();
    }

    private void AddCloneErrors(ClientCreateResult result)
    {
        ModelState.AddErrors(result.Errors, "Input.");

        if (result.Errors.Count == 0)
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Failed to clone client.");
    }

    private async Task<ClientBasicsModel?> LoadSourceClientAsync(CancellationToken cancellationToken)
    {
        ClientBasicsModel? sourceClient =
            await _clientOverviewService.GetClientBasicsAsync(ClientId.Create(SourceClientId), cancellationToken);
        if (sourceClient is not null)
            SourceClientName = string.IsNullOrWhiteSpace(sourceClient.ClientName)
                ? SourceClientId
                : sourceClient.ClientName;

        return sourceClient;
    }
}