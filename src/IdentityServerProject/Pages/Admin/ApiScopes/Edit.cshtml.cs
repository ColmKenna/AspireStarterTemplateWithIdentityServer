using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.ApiScopes;

public sealed class EditModel(IApiScopeEditorService apiScopeEditorService) : PageModel
{
    private readonly IApiScopeEditorService _apiScopeEditorService = apiScopeEditorService;

    // Bound from the query string only (never form body) so a tampered hidden/posted
    // field can never redirect a save/claim edit onto a different scope's row.
    [FromQuery] public string Name { get; set; } = string.Empty;

    [BindProperty] public ResourceEditInputModel Input { get; set; } = new();

    [BindProperty] public ClaimInputModel Claim { get; set; } = new();

    public ApiScopeEditorModel Editor { get; private set; } = new()
    {
        Name = string.Empty,
        DisplayName = null,
        Description = null,
        Claims = []
    };

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            return NotFound();

        ApiScopeEditorModel? editor =
            await _apiScopeEditorService.GetForEditAsync(ScopeName.Create(Name), cancellationToken);
        if (editor is null)
            return NotFound();

        Editor = editor;
        Input = CreateInputModel(editor);

        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            return NotFound();

        if (!ModelState.IsValid)
        {
            ApiScopeEditorModel? editor =
                await _apiScopeEditorService.GetForEditAsync(ScopeName.Create(Name), cancellationToken);
            if (editor is null)
                return NotFound();
            Editor = editor;
            return Page();
        }

        bool success = await _apiScopeEditorService.UpdateBasicsAsync(
            new UpdateApiScopeBasicsCommand(
                ScopeName.Create(Name),
                Input.DisplayName,
                Input.Description,
                Input.Enabled,
                Input.Required,
                Input.Emphasize,
                Input.ShowInDiscoveryDocument),
            cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name = Name });
    }

    public async Task<IActionResult> OnPostAddClaimAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Name))
            return NotFound();

        if (!ModelState.TryValidateClaimType(Claim.ClaimType, out ClaimType claimType))
        {
            ApiScopeEditorModel? editor =
                await _apiScopeEditorService.GetForEditAsync(ScopeName.Create(Name), cancellationToken);
            if (editor is null)
                return NotFound();

            Editor = editor;
            Input = CreateInputModel(editor);
            return Page();
        }

        bool success = await _apiScopeEditorService.AddClaimAsync(ScopeName.Create(Name), claimType,
            cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name = Name });
    }

    public async Task<IActionResult> OnPostRemoveClaimAsync(string name, string claimType,
        CancellationToken cancellationToken)
    {
        bool success = await _apiScopeEditorService.RemoveClaimAsync(ScopeName.Create(name),
            ClaimType.Create(claimType), cancellationToken);
        if (!success)
            return NotFound();

        return RedirectToPage(new { name });
    }

    private static ResourceEditInputModel CreateInputModel(ApiScopeEditorModel editor) => new()
    {
        DisplayName = editor.DisplayName,
        Description = editor.Description,
        Enabled = editor.Enabled,
        Required = editor.Required,
        Emphasize = editor.Emphasize,
        ShowInDiscoveryDocument = editor.ShowInDiscoveryDocument
    };
}