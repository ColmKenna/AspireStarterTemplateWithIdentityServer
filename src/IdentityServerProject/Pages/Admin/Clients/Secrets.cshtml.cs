using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.Clients;

public sealed class SecretsModel(
    IClientSecretsService clientSecretsService,
    ISecretRevealService secretRevealService) : PageModel
{
    private readonly IClientSecretsService _clientSecretsService = clientSecretsService;
    private readonly ISecretRevealService _secretRevealService = secretRevealService;

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = string.Empty;

    [BindProperty]
    [StringLength(ValidationConstants.MaxClientSecretDescriptionLength)]
    public string? Description { get; set; }

    [BindProperty]
    [Display(Name = "Expiration Date")]
    public DateTime? Expiration { get; set; }

    public string? GeneratedSecret { get; set; }

    [TempData] public string? SecretRevealHandle { get; set; }

    [TempData] public string? RevokeErrorMessage { get; set; }

    public ClientSecretsModel Client { get; private set; } = default!;

    public int ActiveTabIndex { get; private set; }

    public bool RevealMode => !string.IsNullOrEmpty(GeneratedSecret);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Id))
            return NotFound();

        string? handle = SecretRevealHandle;
        if (!string.IsNullOrEmpty(handle))
        {
            SecretRevealConsumeResult reveal = await _secretRevealService.ConsumeAsync(
                new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, Id),
                Services.SecretReveals.SecretRevealHandle.Create(handle), cancellationToken);
            if (reveal.Status == SecretRevealConsumeStatus.Revealed)
                GeneratedSecret = reveal.Plaintext;
        }

        ClientSecretsModel? secrets =
            await _clientSecretsService.GetClientSecretsAsync(ClientId.Create(Id), cancellationToken);
        if (secrets is null)
            return NotFound();

        Client = secrets;
        return Page();
    }

    public async Task<IActionResult> OnPostGenerateAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Id))
            return NotFound();

        if (!ModelState.IsValid)
        {
            ActiveTabIndex = 1;
            return await LoadPageAsync(cancellationToken);
        }

        ClientSecretGenerateResult result =
            await _clientSecretsService.GenerateClientSecretAsync(ClientId.Create(Id), Description, Expiration,
                cancellationToken);
        if (!result.Success)
        {
            if (result.Status == AdminMutationStatus.NotFound)
                return NotFound();

            ModelState.AddErrors(result.Errors);
            ActiveTabIndex = 1;

            return await LoadPageAsync(cancellationToken);
        }

        if (!string.IsNullOrEmpty(result.PlaintextSecret))
        {
            SecretRevealTicket ticket = await _secretRevealService.IssueAsync(
                new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, Id),
                result.PlaintextSecret,
                cancellationToken);
            SecretRevealHandle = ticket.Handle;
        }

        return RedirectToPage(new { id = Id });
    }

    public async Task<IActionResult> OnPostRevokeAsync(int secretId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Id))
            return NotFound();

        ClientSecretRevokeResult result =
            await _clientSecretsService.RevokeClientSecretAsync(ClientId.Create(Id), secretId, cancellationToken);
        if (!result.Success)
        {
            if (result.ErrorMessage is "Client not found." or "Secret not found.")
                return NotFound();

            RevokeErrorMessage = result.ErrorMessage;
        }

        return RedirectToPage(new { id = Id });
    }

    private async Task<IActionResult> LoadPageAsync(CancellationToken cancellationToken)
    {
        ClientSecretsModel? secrets =
            await _clientSecretsService.GetClientSecretsAsync(ClientId.Create(Id), cancellationToken);
        if (secrets is null)
            return NotFound();

        Client = secrets;
        return Page();
    }
}