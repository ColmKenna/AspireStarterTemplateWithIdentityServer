namespace IdentityServerProject.Services.Clients;

public sealed class ClientPresetService : IClientPresetService
{
    private static readonly List<ClientPreset> Presets = new()
    {
        new ClientPreset(
            ClientPresetIds.Web,
            "Web Application",
            "Server-side web application (e.g., ASP.NET Core MVC).",
            "🌐",
            true,
            true,
            ["authorization_code"],
            ["openid", "profile"]),

        new ClientPreset(
            ClientPresetIds.SpaBff,
            "Single Page App (BFF)",
            "Single page application using Backend-for-Frontend pattern.",
            "🛡️",
            true,
            true,
            ["authorization_code"],
            ["openid", "profile"]),

        new ClientPreset(
            ClientPresetIds.SpaNoBff,
            "Single Page App (Browser)",
            "Single page application running entirely in the browser.",
            "💻",
            true,
            false,
            ["authorization_code"],
            ["openid", "profile"]),

        new ClientPreset(
            ClientPresetIds.MachineToMachine,
            "Machine to Machine",
            "Non-interactive application or background service.",
            "⚙️",
            false,
            true,
            ["client_credentials"],
            [])
    };

    public IReadOnlyList<ClientPreset> GetAvailablePresets() => Presets;

    public ClientPreset? GetPreset(string id) => Presets.FirstOrDefault(p => p.Id == id);
}