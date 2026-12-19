using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace IdentityServerProject.Pages.Admin.Clients;

public sealed class AuthenticationInputModel
{
    public bool RequirePkce { get; set; }
    public bool RequireClientSecret { get; set; }

    [Display(Name = "Grant Types")] public List<string> GrantTypes { get; set; } = new();

    [Display(Name = "Redirect URIs")] public List<string> RedirectUris { get; set; } = new();

    [Display(Name = "Post-Logout Redirect URIs")]
    public List<string> PostLogoutRedirectUris { get; set; } = new();

    [Display(Name = "Allowed CORS Origins")]
    public List<string> CorsOrigins { get; set; } = new();

    [Display(Name = "Front-channel Logout URI")]
    public string? FrontChannelLogoutUri { get; set; }

    [Display(Name = "Front-channel Logout Session Required")]
    public bool FrontChannelLogoutSessionRequired { get; set; }

    [Display(Name = "Back-channel Logout URI")]
    public string? BackChannelLogoutUri { get; set; }

    [Display(Name = "Back-channel Logout Session Required")]
    public bool BackChannelLogoutSessionRequired { get; set; }
}

public sealed class AuthenticationModel(
    IClientAuthenticationService clientAuthenticationService,
    BackChannelLogoutPolicy? backChannelLogoutPolicy = null) : PageModel
{
    private readonly IClientAuthenticationService _clientAuthenticationService = clientAuthenticationService;
    private readonly BackChannelLogoutPolicy _backChannelLogoutPolicy =
        backChannelLogoutPolicy ?? BackChannelLogoutPolicy.Strict;

    [BindProperty(SupportsGet = true)] public string Id { get; set; } = string.Empty;

    [BindProperty] public AuthenticationInputModel Input { get; set; } = new();

    public string ClientNameDisplay { get; private set; } = string.Empty;
    public bool HasDrifted { get; private set; }
    public string? DriftDetails { get; private set; }
    public int ActiveTabIndex { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Id))
            return NotFound();

        ClientAuthenticationModel? authentication =
            await _clientAuthenticationService.GetClientAuthenticationAsync(ClientId.Create(Id), cancellationToken);
        if (authentication is null)
            return NotFound();

        LoadFromModel(authentication);

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(Id))
            return NotFound();

        NormalizeCollectionInputs();
        ValidateInput();

        if (!ModelState.IsValid)
        {
            ActiveTabIndex = ModelState.Keys.Any(key =>
                key.StartsWith("Input.RedirectUris", StringComparison.Ordinal) ||
                key.StartsWith("Input.PostLogoutRedirectUris", StringComparison.Ordinal) ||
                key.StartsWith("Input.FrontChannelLogoutUri", StringComparison.Ordinal) ||
                key.StartsWith("Input.BackChannelLogoutUri", StringComparison.Ordinal) ||
                key.StartsWith("Input.CorsOrigins", StringComparison.Ordinal))
                ? 1
                : 0;

            return await ReloadPageAsync(cancellationToken);
        }

        var input = new ClientAuthenticationInputModel
        {
            RequirePkce = Input.RequirePkce,
            RequireClientSecret = Input.RequireClientSecret,
            GrantTypes = Input.GrantTypes,
            RedirectUris = Input.RedirectUris,
            PostLogoutRedirectUris = Input.PostLogoutRedirectUris,
            CorsOrigins = Input.CorsOrigins ?? [],
            FrontChannelLogoutUri = Input.FrontChannelLogoutUri,
            FrontChannelLogoutSessionRequired = Input.FrontChannelLogoutSessionRequired,
            BackChannelLogoutUri = Input.BackChannelLogoutUri,
            BackChannelLogoutSessionRequired = Input.BackChannelLogoutSessionRequired
        };

        AdminMutationResult result =
            await _clientAuthenticationService.UpdateClientAuthenticationAsync(ClientId.Create(Id), input, cancellationToken);
        if (result.Status == AdminMutationStatus.NotFound)
            return NotFound();

        if (!result.Succeeded)
        {
            ModelState.AddErrors(result.Errors);
            return await ReloadPageAsync(cancellationToken);
        }

        return RedirectToPage("./Details", new { id = Id });
    }

    private void LoadFromModel(ClientAuthenticationModel authentication)
    {
        ClientNameDisplay = authentication.ClientName;
        HasDrifted = authentication.HasDrifted;
        DriftDetails = authentication.DriftDetails;

        Input.RequirePkce = authentication.RequirePkce;
        Input.RequireClientSecret = authentication.RequireClientSecret;
        Input.GrantTypes = authentication.GrantTypes;
        Input.RedirectUris = authentication.RedirectUris;
        Input.PostLogoutRedirectUris = authentication.PostLogoutRedirectUris;
        Input.CorsOrigins = authentication.AllowedCorsOrigins;
        Input.FrontChannelLogoutUri = authentication.FrontChannelLogoutUri;
        Input.FrontChannelLogoutSessionRequired = authentication.FrontChannelLogoutSessionRequired;
        Input.BackChannelLogoutUri = authentication.BackChannelLogoutUri;
        Input.BackChannelLogoutSessionRequired = authentication.BackChannelLogoutSessionRequired;
    }

    private void NormalizeCollectionInputs()
    {
        Input.GrantTypes ??= [];
        Input.RedirectUris ??= [];
        Input.PostLogoutRedirectUris ??= [];
        Input.CorsOrigins ??= [];
    }

    private void ValidateInput()
    {
        var errors = new ValidationErrorDictionary();
        ClientAuthenticationValidator.ValidateAndNormalize(
            Input.GrantTypes,
            Input.RedirectUris,
            Input.PostLogoutRedirectUris,
            Input.CorsOrigins,
            errors,
            fieldPrefix: "Input.",
            requireGrantType: true,
            validateLogoutUris: true,
            frontChannelLogoutUri: Input.FrontChannelLogoutUri,
            backChannelLogoutUri: Input.BackChannelLogoutUri,
            backChannelLogoutPolicy: _backChannelLogoutPolicy);

        if (errors.HasErrors)
            ModelState.AddErrors(errors);
    }

    private async Task<IActionResult> ReloadPageAsync(CancellationToken cancellationToken)
    {
        ClientAuthenticationModel? authentication =
            await _clientAuthenticationService.GetClientAuthenticationAsync(ClientId.Create(Id), cancellationToken);
        if (authentication is null)
            return NotFound();

        ClientNameDisplay = authentication.ClientName;
        HasDrifted = authentication.HasDrifted;
        DriftDetails = authentication.DriftDetails;
        return Page();
    }
}