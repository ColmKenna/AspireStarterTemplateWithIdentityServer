using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.ApiScopes;

public sealed class CreateInputModel
{
    [Required(ErrorMessage = "Scope name is required")]
    [StringLength(200, ErrorMessage = "Scope name must not exceed 200 characters")]
    [Display(Name = "Scope Name")]
    public string Name { get; set; } = string.Empty;

    [StringLength(200, ErrorMessage = "Display name must not exceed 200 characters")]
    [Display(Name = "Display Name")]
    public string? DisplayName { get; set; }

    [StringLength(1000, ErrorMessage = "Description must not exceed 1000 characters")]
    public string? Description { get; set; }
}

public sealed class CreateModel(IApiScopeEditorService apiScopeEditorService) : PageModel
{
    private readonly IApiScopeEditorService _apiScopeEditorService = apiScopeEditorService;

    [BindProperty] public CreateInputModel Input { get; set; } = new();

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return Page();

        if (string.IsNullOrWhiteSpace(Input.Name))
        {
            ModelState.AddFieldError(nameof(Input), nameof(Input.Name), "Scope name is required");
            return Page();
        }

        AdminMutationResult result = await _apiScopeEditorService.CreateAsync(
            new CreateApiScopeCommand(
                ScopeName.Create(Input.Name),
                Input.DisplayName,
                Input.Description),
            cancellationToken);

        if (!result.Succeeded)
        {
            ModelState.AddFieldError(nameof(Input), nameof(Input.Name), result.ErrorMessage ?? "Failed to create scope.");
            return Page();
        }

        return RedirectToPage("./Edit", new { name = Input.Name });
    }
}