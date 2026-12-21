using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Client = Duende.IdentityServer.Models.Client;
using Secret = Duende.IdentityServer.Models.Secret;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientAuthenticationServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientAuthenticationServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedClientAsync(Client client)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(client.ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetClientAuthenticationWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result =
                await service.GetClientAuthenticationAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task Should_ReturnCurrentConfiguration_When_GetClientAuthenticationWithExistingClient()
    {
        string clientId = "auth-client-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Authentication Test Client",
            RequirePkce = true,
            RequireClientSecret = true,
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
            AllowedCorsOrigins = new List<string> { "https://localhost:5001" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result!.RequirePkce);
            Assert.True(result.RequireClientSecret);
            Assert.Equal(new[] { "authorization_code" }, result.GrantTypes);
            Assert.Equal(new[] { "https://localhost:5001/signin-oidc" }, result.RedirectUris);
            Assert.Equal(new[] { "https://localhost:5001" }, result.AllowedCorsOrigins);
            Assert.False(result.HasDrifted);
        });
    }

    [Fact]
    public async Task Should_AddAndRemoveRedirectUrisAndCorsOrigins_When_UpdateClientAuthentication()
    {
        string clientId = "auth-update-uris-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "URI Update Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://old.example.com/callback" },
            AllowedCorsOrigins = new List<string>(),
            ClientSecrets = new List<Secret> { new("secret".Sha256()) }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();

            var input = new ClientAuthenticationInputModel
            {
                RequirePkce = true,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://new.example.com/callback" },
                CorsOrigins = new List<string> { "https://new.example.com" }
            };

            AdminMutationResult updateResult =
                await service.UpdateClientAuthenticationAsync(ClientId.Create(clientId), input);
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Equal(new[] { "https://new.example.com/callback" }, result!.RedirectUris);
            Assert.DoesNotContain("https://old.example.com/callback", result.RedirectUris);
            Assert.Equal(new[] { "https://new.example.com" }, result.AllowedCorsOrigins);
        });
    }

    [Fact]
    public async Task Should_ChangeGrantTypes_When_UpdateClientAuthentication()
    {
        string clientId = "auth-update-grants-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Grant Type Update Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            ClientSecrets = new List<Secret> { new("secret".Sha256()) }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();

            var input = new ClientAuthenticationInputModel
            {
                RequirePkce = false,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "client_credentials" },
                RedirectUris = new List<string>(),
                CorsOrigins = new List<string>()
            };

            AdminMutationResult updateResult =
                await service.UpdateClientAuthenticationAsync(ClientId.Create(clientId), input);
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Equal(new[] { "client_credentials" }, result!.GrantTypes);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_UpdateClientAuthenticationWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            AdminMutationResult result = await service.UpdateClientAuthenticationAsync(
                ClientId.Create("unknown-client"), new ClientAuthenticationInputModel
                {
                    GrantTypes = new List<string> { "client_credentials" }
                });

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_HaveNoDrift_When_GetClientAuthenticationWithNoPresetRecorded()
    {
        // Legacy/manually-created client with no admin:preset ClientProperty - nothing to drift from.
        string clientId = "auth-legacy-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Legacy Client",
            RequirePkce = false,
            RequireClientSecret = false,
            AllowedGrantTypes = new List<string> { "implicit" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.HasDrifted);
            Assert.Null(result.DriftDetails);
        });
    }

    [Fact]
    public async Task Should_HaveNoDrift_When_GetClientAuthenticationWithConfigMatchingRecordedPreset()
    {
        string clientId = "auth-matching-preset-" + Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client entity = new Client
            {
                ClientId = clientId,
                ClientName = "Matching Preset Client",
                RequirePkce = true,
                RequireClientSecret = true,
                AllowedGrantTypes = new List<string> { "authorization_code" }
            }.ToEntity();
            entity.Properties.Add(new ClientProperty
            {
                Key = ClientCreateService.PresetPropertyKey,
                Value = "web"
            });
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.HasDrifted);
        });
    }

    [Fact]
    public async Task Should_HaveDrift_When_GetClientAuthenticationWithConfigDivergingFromRecordedPreset()
    {
        string clientId = "auth-drifted-preset-" + Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            // Created as "web" preset (PKCE + secret required, authorization_code) but later
            // reconfigured to drop the client secret requirement - a real-world drift scenario.
            Duende.IdentityServer.EntityFramework.Entities.Client entity = new Client
            {
                ClientId = clientId,
                ClientName = "Drifted Preset Client",
                RequirePkce = true,
                RequireClientSecret = false,
                AllowedGrantTypes = new List<string> { "authorization_code" }
            }.ToEntity();
            entity.Properties.Add(new ClientProperty
            {
                Key = ClientCreateService.PresetPropertyKey,
                Value = "web"
            });
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            ClientAuthenticationModel? result = await service.GetClientAuthenticationAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result!.HasDrifted);
            Assert.Contains("Client secret", result.DriftDetails);
        });
    }

    [Fact]
    public async Task Should_UseScopedLoaderAndPreserveUnloadedCollections_When_UpdateClientAuthentication()
    {
        string clientId = "auth-scoped-loader-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Scoped Auth Loader Client",
            RequirePkce = true,
            RequireClientSecret = true,
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://old.example.com/callback" },
            PostLogoutRedirectUris = new List<string> { "https://old.example.com/signout" },
            AllowedCorsOrigins = new List<string> { "https://old.example.com" },
            ClientSecrets = new List<Secret> { new("secret".Sha256()) },
            AllowedScopes = new List<string> { "openid", "profile", "api.read" },
            Claims = new List<Duende.IdentityServer.Models.ClientClaim> { new("tenant", "acme") },
            IdentityProviderRestrictions = new List<string> { "google" },
            Properties = new Dictionary<string, string> { ["custom:tag"] = "keep-me" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        AdminMutationResult updateResult = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            updateResult = await service.UpdateClientAuthenticationAsync(
                ClientId.Create(clientId),
                new ClientAuthenticationInputModel
                {
                    RequirePkce = true,
                    RequireClientSecret = true,
                    GrantTypes = new List<string> { "authorization_code" },
                    RedirectUris = new List<string> { "https://new.example.com/callback" },
                    PostLogoutRedirectUris = new List<string> { "https://new.example.com/signout" },
                    CorsOrigins = new List<string> { "https://new.example.com" }
                });
        });

        Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);
        string[] selectCommands = capture.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(6, capture.ReadCount);
        Assert.Equal(6, selectCommands.Length);

        foreach (string sql in selectCommands)
        {
            Assert.DoesNotContain("ClientScopes", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ClientClaims\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientIdPRestrictions", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientProperties", sql, StringComparison.Ordinal);
        }

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client persisted = await configDb.Clients
                .AsNoTracking()
                .AsSplitQuery()
                .Include(c => c.AllowedGrantTypes)
                .Include(c => c.RedirectUris)
                .Include(c => c.PostLogoutRedirectUris)
                .Include(c => c.AllowedCorsOrigins)
                .Include(c => c.AllowedScopes)
                .Include(c => c.ClientSecrets)
                .Include(c => c.Claims)
                .Include(c => c.IdentityProviderRestrictions)
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal(new[] { "https://new.example.com/callback" },
                persisted.RedirectUris.Select(u => u.RedirectUri));
            Assert.Equal(new[] { "https://new.example.com/signout" },
                persisted.PostLogoutRedirectUris.Select(u => u.PostLogoutRedirectUri));
            Assert.Equal(new[] { "https://new.example.com" },
                persisted.AllowedCorsOrigins.Select(o => o.Origin));
            Assert.Equal(
                new[] { "api.read", "openid", "profile" },
                persisted.AllowedScopes.Select(s => s.Scope).OrderBy(s => s, StringComparer.Ordinal));
            Assert.Single(persisted.ClientSecrets);
            Assert.Contains(persisted.Claims, c => c.Type == "tenant" && c.Value == "acme");
            Assert.Equal(new[] { "google" },
                persisted.IdentityProviderRestrictions.Select(r => r.Provider));
            Assert.Contains(persisted.Properties, p => p.Key == "custom:tag" && p.Value == "keep-me");
        });
    }

    [Fact]
    public async Task Should_RejectInvalidDuendeConfigurationWithoutMutating_When_UpdateClientAuthenticationRequiresSecretWithNoSecrets()
    {
        string clientId = "auth-invalid-duende-" + Guid.NewGuid().ToString("N");
        await SeedClientAsync(new Client
        {
            ClientId = clientId,
            ClientName = "Invalid Duende Auth Client",
            RequirePkce = true,
            RequireClientSecret = false,
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://original.example.com/callback" },
            ClientSecrets = new List<Secret>()
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        AdminMutationResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService service = sp.GetRequiredService<IClientAuthenticationService>();
            result = await service.UpdateClientAuthenticationAsync(
                ClientId.Create(clientId),
                new ClientAuthenticationInputModel
                {
                    RequirePkce = true,
                    RequireClientSecret = true,
                    GrantTypes = new List<string> { "authorization_code" },
                    RedirectUris = new List<string> { "https://changed.example.com/callback" }
                });
        });

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.True(result.Errors.ContainsKey("Input.GrantTypes"));
        Assert.Equal(6, capture.ReadCount);
        Assert.DoesNotContain(capture.Commands,
            c => c.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));

        await _factory.RunInScopeAsync(async sp =>
        {
            Duende.IdentityServer.EntityFramework.Entities.Client persisted = await sp
                .GetRequiredService<ConfigurationDbContext>().Clients
                .AsNoTracking()
                .Include(c => c.RedirectUris)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.False(persisted.RequireClientSecret);
            Assert.Equal(new[] { "https://original.example.com/callback" },
                persisted.RedirectUris.Select(u => u.RedirectUri));
        });
    }
}