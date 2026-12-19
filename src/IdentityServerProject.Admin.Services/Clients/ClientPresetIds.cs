namespace IdentityServerProject.Services.Clients;

/// <summary>
///     Identifiers of the client presets offered on the Create Client page. They are stored on the
///     client as the <see cref="ClientCreateService.PresetPropertyKey" /> property, so changing a
///     value orphans every client created with the old one.
/// </summary>
public static class ClientPresetIds
{
    public const string Web = "web";
    public const string SpaBff = "spa-bff";
    public const string SpaNoBff = "spa-nobff";
    public const string MachineToMachine = "m2m";
}
