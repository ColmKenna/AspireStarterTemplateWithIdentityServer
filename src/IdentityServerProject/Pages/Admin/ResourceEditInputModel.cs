using System.ComponentModel.DataAnnotations;
using IdentityServerProject.Services.Validation;

namespace IdentityServerProject.Pages.Admin;

public sealed class ResourceEditInputModel
{
    [StringLength(200)]
    [Display(Name = "Display Name")]
    public string? DisplayName { get; set; }

    [StringLength(1000)]
    [Display(Name = "Description")]
    public string? Description { get; set; }

    [Display(Name = "Enabled")]
    public bool Enabled { get; set; } = true;

    [Display(Name = "Required")]
    public bool Required { get; set; }

    [Display(Name = "Emphasize")]
    public bool Emphasize { get; set; }

    [Display(Name = "Show in Discovery Document")]
    public bool ShowInDiscoveryDocument { get; set; } = true;
}

public sealed class ClaimInputModel
{
    [StringLength(ValidationConstants.MaxClaimTypeLength)]
    public string? ClaimType { get; set; }
}
