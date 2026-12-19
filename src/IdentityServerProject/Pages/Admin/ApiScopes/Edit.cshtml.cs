using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.ApiScopes;

public sealed class EditInputModel
{
    [StringLength(200)]
    [Display(Name = "Display Name")]
    public string? DisplayName { get; set; }

    [StringLength(1000)] public string? Description { get; set; }

    public bool Enabled { get; set; } = true;

    public bool Required { get; set; }

    public bool Emphasize { get; set; }

    [Display(Name = "Show in Discovery Document")]
    public bool ShowInDiscoveryDocument { get; set; } = true;
}

public sealed class EditModel(IApiScopeEditorService apiScopeEditorService) : PageModel
{
    private readonly IApiScopeEditorService _apiScopeEditorService = apiScopeEditorService;

    // Bound from the query string only (never form body) so a tampered hidden/posted
    // field can never redirect a save/claim edit onto a different scope's row.
    [FromQuery] public string Name { get; set; } = string.Empty;

    [BindProperty] public EditInputModel Input { get; set; } = new();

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
        Input = new EditInputModel
        {
            DisplayName = editor.DisplayName,
            Description = editor.Description,
            Enabled = editor.Enabled,
            Required = editor.Required,
            Emphasize = editor.Emphasize,
            ShowInDiscoveryDocument = editor.ShowInDiscoveryDocument
        };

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

        ClaimType claimType = ClaimType.Create(Claim.ClaimType);
        if (!claimType.IsValid)
        {
            if (ModelState["Claim.ClaimType"]?.Errors.Count is null or 0)
            {
                ModelState.AddModelError("Claim.ClaimType",
                    claimType.IsEmpty
                        ? "Claim type is required."
                        : $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.");
            }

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

    private static EditInputModel CreateInputModel(ApiScopeEditorModel editor) => new()
    {
        DisplayName = editor.DisplayName,
        Description = editor.Description,
        Enabled = editor.Enabled,
        Required = editor.Required,
        Emphasize = editor.Emphasize,
        ShowInDiscoveryDocument = editor.ShowInDiscoveryDocument
    };

    public sealed class ClaimInputModel
    {
        [StringLength(ValidationConstants.MaxClaimTypeLength)]
        public string? ClaimType { get; set; }
    }
}