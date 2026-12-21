using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Duende.IdentityServer.Models.HashExtensions;
using ApiScopeModel = Duende.IdentityServer.Models.ApiScope;
using ClientModel = Duende.IdentityServer.Models.Client;
using IdentityResourceModel = Duende.IdentityServer.Models.IdentityResource;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientPermissionsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientPermissionsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedScopesAsync(string tag)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            if (!await configDb.IdentityResources.AnyAsync(r => r.Name == "openid"))
            {
                configDb.IdentityResources.Add(
                    new IdentityResourceModel("openid", new List<string> { "sub" }).ToEntity());
                configDb.IdentityResources.Add(new IdentityResourceModel("profile", new List<string> { "name" })
                    .ToEntity());
            }

            configDb.ApiScopes.Add(new ApiScopeModel($"{tag}.read", "Read Access").ToEntity());
            configDb.ApiScopes.Add(new ApiScopeModel($"{tag}.write", "Write Access").ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    private async Task SeedClientAsync(ClientModel client)
    {
        Client entity = client.ToEntity();
        bool isM2M = client.AllowedGrantTypes.Contains("client_credentials");

        if (isM2M)
        {
            entity.RequireClientSecret = true;
            entity.RequirePkce = false;
            entity.ClientSecrets = new List<ClientSecret>
            {
                new() { Value = "secret".Sha256(), Type = "SharedSecret" }
            };
        }
        else
        {
            entity.RequireClientSecret = false;
            entity.RequirePkce = true;
            if (entity.AllowedGrantTypes.Any(g => g.GrantType == "authorization_code") &&
                (entity.RedirectUris == null || entity.RedirectUris.Count == 0))
                entity.RedirectUris = new List<ClientRedirectUri>
                    { new() { RedirectUri = "https://example.com/callback" } };
        }

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(entity);
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetClientPermissionsWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result =
                await service.GetClientPermissionsAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task Should_ReturnAllowedAndAvailableScopes_When_GetClientPermissionsWithExistingClient()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-get-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Get Permissions Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.Equal(clientId, result!.ClientId);
            Assert.True(result.IsInteractive);
            Assert.Contains("openid", result.AllowedScopes);
            Assert.Contains($"{tag}.read", result.AllowedScopes);
            Assert.Contains($"{tag}.write", result.AvailableApiScopes);
        });
    }

    [Fact]
    public async Task Should_UseAdditiveSplitQueries_When_GetClientPermissionsWithClientHavingMultipleCollections()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-split-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Split Permissions Client",
            AllowedGrantTypes = new List<string> { "authorization_code", "client_credentials" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.True(result.IsInteractive);
            Assert.Equal(new[] { "openid", $"{tag}.read" }, result.AllowedScopes);
        });

        Assert.Equal(5, capture.ReadCount);
    }

    [Fact]
    public async Task Should_EnforceOpenIdEvenWhenOmitted_When_UpdateClientPermissionsInteractiveClient()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-enforce-openid";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Enforce OpenId Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { $"{tag}.read" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Contains("openid", result!.AllowedScopes);
            Assert.Contains($"{tag}.read", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task Should_StripIdentityScopesEvenIfSubmitted_When_UpdateClientPermissionsWithM2MClient()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-strip-identity";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Strip Identity Client",
            AllowedGrantTypes = new List<string> { "client_credentials" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", "profile", $"{tag}.write" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.DoesNotContain("openid", result!.AllowedScopes);
            Assert.DoesNotContain("profile", result.AllowedScopes);
            Assert.Contains($"{tag}.write", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task Should_AddAndRemoveApiScopes_When_UpdateClientPermissions()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-add-remove-api";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Add Remove API Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();

            AdminMutationResult updateResult = await service.UpdateClientPermissionsAsync(ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", $"{tag}.write" }));
            Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);

            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));
            Assert.NotNull(result);
            Assert.Contains($"{tag}.write", result!.AllowedScopes);
            Assert.DoesNotContain($"{tag}.read", result.AllowedScopes);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_UpdateClientPermissionsWithNonExistentClient()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create("non-existent-client-id-xyz"), ScopeSet.FromStrings(new[] { "openid" }));
            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReturnFieldErrorWithoutMutation_When_UpdateClientPermissionsWithUnknownScope()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);
        string clientId = $"{tag}-unknown-scope";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Unknown Scope Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", "scope.that.is.not.configured" }));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("Input.AllowedScopes"));

            Client persisted = await sp.GetRequiredService<ConfigurationDbContext>().Clients
                .AsNoTracking().Include(client => client.AllowedScopes)
                .SingleAsync(client => client.ClientId == clientId);
            Assert.Equal(
                new[] { "openid", $"{tag}.read" }.OrderBy(scope => scope),
                persisted.AllowedScopes.Select(scope => scope.Scope).OrderBy(scope => scope));
        });
    }

    [Fact]
    public async Task Should_SkipIdentityResourcesQueryAndExecuteFourReadCommands_When_GetClientPermissionsWithM2MClient()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-m2m-read-count";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "M2M Read Count Client",
            AllowedGrantTypes = new List<string> { "client_credentials" },
            AllowedScopes = new List<string> { $"{tag}.read" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ClientPermissionsModel? result = await service.GetClientPermissionsAsync(ClientId.Create(clientId));

            Assert.NotNull(result);
            Assert.False(result!.IsInteractive);
            Assert.Empty(result.AvailableIdentityScopes);
            Assert.Contains($"{tag}.read", result.AvailableApiScopes);
        });

        Assert.Equal(4, capture.ReadCount);
        Assert.DoesNotContain(
            capture.Commands,
            cmd => cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_UseTargetedSqlWhereInPredicatesForIdentityAndApiScopes_When_UpdateClientPermissions()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-targeted-sql";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Targeted SQL Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", $"{tag}.read", $"{tag}.write" }));

            Assert.True(result.Succeeded, result.ErrorMessage);
        });

        string[] identityQueries = capture.Commands
            .Where(cmd => cmd.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                          && cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string[] apiScopeQueries = capture.Commands
            .Where(cmd => cmd.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                          && cmd.Contains("ApiScopes", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Assert.Single(identityQueries);
        Assert.Contains("WHERE", identityQueries[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IN (", identityQueries[0], StringComparison.OrdinalIgnoreCase);

        Assert.Single(apiScopeQueries);
        Assert.Contains("WHERE", apiScopeQueries[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IN (", apiScopeQueries[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_SkipAllScopeTableQueries_When_UpdateClientPermissionsWithM2MWithEmptyScopes()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-m2m-empty-scopes";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "M2M Empty Scopes Client",
            AllowedGrantTypes = new List<string> { "client_credentials" },
            AllowedScopes = new List<string> { $"{tag}.read" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.Empty);

            Assert.True(result.Succeeded, result.ErrorMessage);
        });

        Assert.DoesNotContain(
            capture.Commands,
            cmd => cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            capture.Commands,
            cmd => cmd.Contains("ApiScopes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Should_UseOrdinalCaseSensitiveScopeLookup_When_UpdateClientPermissions()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-case-sensitive";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Case Sensitive Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            AllowedScopes = new List<string> { "openid" }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            ScopeSet requestedScopes = ScopeSet.FromStrings(new[] { "OPENID", $"{tag}.READ" });
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                requestedScopes);

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.TryGetValue("Input.AllowedScopes", out string[]? messages));
            // ScopeSet orders its values, and the random tag can sort either side of OPENID.
            Assert.Contains($"Unknown scope(s): {string.Join(", ", requestedScopes.ToValues())}.", messages!);
        });
    }

    [Fact]
    public async Task Should_ReturnExactError_When_UpdateClientPermissionsInteractiveClientWithoutConfiguredOpenId()
    {
        using var isolatedFactory = new AdminWebFactory();
        string tag = Guid.NewGuid().ToString("N");
        string clientId = $"{tag}-missing-openid";

        await isolatedFactory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(new ApiScopeModel($"{tag}.read", "Read Access").ToEntity());
            configDb.Clients.Add(new ClientModel
            {
                ClientId = clientId,
                ClientName = "Missing OpenId Client",
                RequireClientSecret = false,
                RequirePkce = true,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://example.com/callback" }
            }.ToEntity());
            await configDb.SaveChangesAsync();
        });

        await isolatedFactory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            AdminMutationResult result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { $"{tag}.read" }));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.TryGetValue("Input.AllowedScopes", out string[]? messages));
            Assert.Contains("The required 'openid' identity resource is not configured.", messages!);
        });
    }

    [Fact]
    public async Task Should_UseScopedLoaderAndPreserveUnloadedCollections_When_UpdateClientPermissions()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-scoped-permissions";
        await SeedClientAsync(new ClientModel
        {
            ClientId = clientId,
            ClientName = "Scoped Permissions Client",
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://example.com/callback" },
            PostLogoutRedirectUris = new List<string> { "https://example.com/signout" },
            AllowedCorsOrigins = new List<string> { "https://example.com" },
            AllowedScopes = new List<string> { "openid", $"{tag}.read" },
            Claims = new List<Duende.IdentityServer.Models.ClientClaim> { new("tenant", "acme") },
            IdentityProviderRestrictions = new List<string> { "google" },
            Properties = new Dictionary<string, string> { ["custom:tag"] = "keep-me" }
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        AdminMutationResult updateResult = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            updateResult = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", $"{tag}.write" }));
        });

        Assert.True(updateResult.Succeeded, updateResult.ErrorMessage);
        string[] selectCommands = capture.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string[] scopeLookupSelects = selectCommands
            .Where(c => c.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase)
                        || c.Contains("ApiScopes", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string[] clientGraphSelects = selectCommands
            .Except(scopeLookupSelects)
            .ToArray();

        Assert.Equal(2, scopeLookupSelects.Length);
        Assert.Equal(5, clientGraphSelects.Length);
        Assert.Equal(7, capture.ReadCount);

        foreach (string sql in selectCommands)
        {
            Assert.DoesNotContain("ClientPostLogoutRedirectUris", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientCorsOrigins", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ClientClaims\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientIdPRestrictions", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientProperties", sql, StringComparison.Ordinal);
        }

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Client persisted = await configDb.Clients
                .AsNoTracking()
                .AsSplitQuery()
                .Include(c => c.AllowedGrantTypes)
                .Include(c => c.RedirectUris)
                .Include(c => c.PostLogoutRedirectUris)
                .Include(c => c.AllowedCorsOrigins)
                .Include(c => c.AllowedScopes)
                .Include(c => c.Claims)
                .Include(c => c.IdentityProviderRestrictions)
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal(
                new[] { "openid", $"{tag}.write" }.OrderBy(s => s, StringComparer.Ordinal),
                persisted.AllowedScopes.Select(s => s.Scope).OrderBy(s => s, StringComparer.Ordinal));
            Assert.Equal(new[] { "https://example.com/signout" },
                persisted.PostLogoutRedirectUris.Select(u => u.PostLogoutRedirectUri));
            Assert.Equal(new[] { "https://example.com" },
                persisted.AllowedCorsOrigins.Select(o => o.Origin));
            Assert.Contains(persisted.Claims, c => c.Type == "tenant" && c.Value == "acme");
            Assert.Equal(new[] { "google" },
                persisted.IdentityProviderRestrictions.Select(r => r.Provider));
            Assert.Contains(persisted.Properties, p => p.Key == "custom:tag" && p.Value == "keep-me");
        });
    }

    [Fact]
    public async Task Should_RejectInvalidDuendeConfigurationWithoutMutating_When_UpdateClientPermissionsRequiresSecretWithNoSecrets()
    {
        string tag = Guid.NewGuid().ToString("N");
        await SeedScopesAsync(tag);

        string clientId = $"{tag}-invalid-duende-permissions";
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(new ClientModel
            {
                ClientId = clientId,
                ClientName = "Invalid Duende Permissions Client",
                RequireClientSecret = true,
                RequirePkce = true,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://example.com/callback" },
                AllowedScopes = new List<string> { "openid", $"{tag}.read" },
                ClientSecrets = new List<Duende.IdentityServer.Models.Secret>()
            }.ToEntity());
            await configDb.SaveChangesAsync();
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        AdminMutationResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientPermissionsService service = sp.GetRequiredService<IClientPermissionsService>();
            result = await service.UpdateClientPermissionsAsync(
                ClientId.Create(clientId),
                ScopeSet.FromStrings(new[] { "openid", $"{tag}.write" }));
        });

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.True(result.Errors.ContainsKey("Input.AllowedScopes"));
        Assert.Equal(7, capture.ReadCount);
        Assert.DoesNotContain(capture.Commands,
            c => c.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase)
                 || c.TrimStart().StartsWith("DELETE", StringComparison.OrdinalIgnoreCase)
                 || c.TrimStart().StartsWith("INSERT", StringComparison.OrdinalIgnoreCase));

        await _factory.RunInScopeAsync(async sp =>
        {
            Client persisted = await sp.GetRequiredService<ConfigurationDbContext>().Clients
                .AsNoTracking()
                .Include(c => c.AllowedScopes)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal(
                new[] { "openid", $"{tag}.read" }.OrderBy(s => s, StringComparer.Ordinal),
                persisted.AllowedScopes.Select(s => s.Scope).OrderBy(s => s, StringComparer.Ordinal));
        });
    }
}