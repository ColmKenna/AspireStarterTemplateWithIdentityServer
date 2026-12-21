using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.SecretReveals;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.Clients;

public sealed class CreateModel(
    IClientCreateService clientCreateService,
    IClientPresetService clientPresetService,
    ISecretRevealService secretRevealService) : PageModel
{
    private readonly IClientCreateService _clientCreateService = clientCreateService;
    private readonly IClientPresetService _clientPresetService = clientPresetService;
    private readonly ISecretRevealService _secretRevealService = secretRevealService;

    [BindProperty] public ClientCreateInputModel Input { get; set; } = new();

    public string? CreatedSecret { get; set; }

    public string? CreatedClientId { get; set; }

    [TempData] public string? SecretRevealHandle { get; set; }

    public bool RevealMode => !string.IsNullOrEmpty(CreatedSecret);

    public List<string> AvailableScopes { get; set; } = [];

    public IReadOnlyList<ClientPreset> AvailablePresets { get; private set; } = [];

    public async Task OnGetAsync(string? clientId, CancellationToken cancellationToken)
    {
        AvailablePresets = _clientPresetService.GetAvailablePresets();
        await LoadAvailableScopesAsync(cancellationToken);

        CreatedSecret = await _secretRevealService.TryConsumePlaintextAsync(
            SecretRevealPurpose.ClientCreated,
            clientId,
            SecretRevealHandle,
            cancellationToken);

        CreatedClientId = clientId;

        if (string.IsNullOrWhiteSpace(Input.ClientId) && string.IsNullOrWhiteSpace(CreatedClientId))
            ApplyPresetDefaults("web");
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            AvailablePresets = _clientPresetService.GetAvailablePresets();
            await LoadAvailableScopesAsync(cancellationToken);
            return Page();
        }

        ClientCreateResult result = await _clientCreateService.CreateClientAsync(Input, cancellationToken);
        if (!result.Success)
        {
            ModelState.AddErrors(result.Errors, "Input.");

            if (result.Errors.Count == 0)
                ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Failed to create client.");
            AvailablePresets = _clientPresetService.GetAvailablePresets();
            await LoadAvailableScopesAsync(cancellationToken);
            return Page();
        }

        if (await _secretRevealService.IssueHandleAsync(
                SecretRevealPurpose.ClientCreated,
                result.ClientId!,
                result.PlaintextSecret,
                cancellationToken) is { } handle)
            SecretRevealHandle = handle;

        return RedirectToPage("./Create", new { clientId = result.ClientId });
    }

    private void ApplyPresetDefaults(string presetId)
    {
        Input.SelectedPreset = presetId;
        ClientPreset? preset = _clientPresetService.GetPreset(presetId) ?? _clientPresetService.GetPreset("web");

        if (preset is not null)
        {
            Input.RequirePkce = preset.RequirePkce;
            Input.RequireClientSecret = preset.RequireClientSecret;
            Input.GrantTypes = preset.GrantTypes.ToList();
            Input.AllowedScopes = preset.AllowedScopes.ToList();
        }
    }

    private async Task LoadAvailableScopesAsync(CancellationToken cancellationToken) =>
        AvailableScopes = await _clientCreateService.GetAvailableScopesAsync(cancellationToken);
}