using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Client = Duende.IdentityServer.Models.Client;
using Secret = Duende.IdentityServer.Models.Secret;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientDetailsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientDetailsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static Client MakeClient(
        string clientId,
        string clientName,
        string description = "Test description",
        bool enabled = true,
        bool requirePkce = true,
        bool requireClientSecret = true,
        bool requireConsent = false,
        bool allowOfflineAccess = true,
        int accessTokenLifetime = 300)
    {
        return new Client
        {
            ClientId = clientId,
            ClientName = clientName,
            Description = description,
            Enabled = enabled,
            RequirePkce = requirePkce,
            RequireClientSecret = requireClientSecret,
            RequireConsent = requireConsent,
            AllowOfflineAccess = allowOfflineAccess,
            AccessTokenLifetime = accessTokenLifetime,
            AllowedGrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://localhost:5001/signin-oidc", "https://localhost:5001/callback" },
            AllowedCorsOrigins = new List<string>(),
            ClientSecrets = new List<Secret> { new("hashed_secret") },
            AllowedScopes = new List<string> { "openid", "profile", "coop.market.api" }
        };
    }

    private async Task SeedAsync(params Client[] clients)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            foreach (Client client in clients) configDb.Clients.Add(client.ToEntity());
            await configDb.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GetClientDetailsAsync_NonExistentClient_ReturnsNull()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ClientDetailsModel? result =
                await service.GetClientDetailsAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task GetClientDetailsAsync_ExistingClient_ReturnsMappedDetails()
    {
        string clientId = "coop.market.razor." + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Co-op Market Razor Client"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            ClientDetailsModel? details = await service.GetClientDetailsAsync(ClientId.Create(clientId));

            Assert.NotNull(details);
            Assert.Equal(clientId, details!.ClientId);
            Assert.Equal("Co-op Market Razor Client", details.ClientName);
            Assert.Equal("Test description", details.Description);
            Assert.True(details.Enabled);
            Assert.True(details.RequirePkce);
            Assert.True(details.RequireClientSecret);
            Assert.False(details.RequireConsent);
            Assert.True(details.AllowOfflineAccess);
            Assert.Equal(300, details.AccessTokenLifetime.Seconds);
            Assert.Equal("authorization_code", details.AllowedGrantTypes);
            Assert.Equal(2, details.RedirectUrisCount);
            Assert.Equal(0, details.CorsOriginsCount);
            Assert.Equal(1, details.SecretsCount);
            Assert.Equal(3, details.AllowedScopesCount);
            Assert.Equal(new[] { "openid", "profile", "coop.market.api" }, details.AllowedScopes);
        });
    }

    [Fact]
    public async Task ToggleClientStatusAsync_ExistingClient_TogglesEnabledFlag()
    {
        string clientId = "toggle-client-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Toggle Client", enabled: true));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            bool firstToggle = await service.ToggleClientStatusAsync(ClientId.Create(clientId));
            Assert.True(firstToggle);

            ClientDetailsModel? detailsAfterFirst = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(detailsAfterFirst);
            Assert.False(detailsAfterFirst!.Enabled);

            bool secondToggle = await service.ToggleClientStatusAsync(ClientId.Create(clientId));
            Assert.True(secondToggle);

            ClientDetailsModel? detailsAfterSecond = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(detailsAfterSecond);
            Assert.True(detailsAfterSecond!.Enabled);
        });
    }

    [Fact]
    public async Task ToggleClientStatusAsync_NonExistentClient_ReturnsFalse()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            bool result = await service.ToggleClientStatusAsync(ClientId.Create("non-existent-client-id-abc"));
            Assert.False(result);
        });
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_ExistingClient_UpdatesNameAndDescription()
    {
        string clientId = "basics-client-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Original Name", "Original Description"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            AdminMutationResult result =
                await service.UpdateClientBasicsAsync(ClientId.Create(clientId), "New Name", "New Description");
            Assert.True(result.Succeeded, result.ErrorMessage);

            ClientDetailsModel? details = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(details);
            Assert.Equal("New Name", details!.ClientName);
            Assert.Equal("New Description", details.Description);
        });
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_NonExistentClient_ReturnsFalse()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            AdminMutationResult result =
                await service.UpdateClientBasicsAsync(ClientId.Create("non-existent-client-id-abc"), "New Name",
                    "New Description");
            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task DeleteClientAsync_EnabledClient_IsBlocked()
    {
        string clientId = "delete-enabled-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Enabled Client", enabled: true));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create(clientId));

            Assert.False(result.Success);
            Assert.Equal("Client must be disabled before it can be deleted.", result.ErrorMessage);

            ClientDetailsModel? stillExists = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(stillExists);
        });
    }

    [Fact]
    public async Task DeleteClientAsync_DisabledLessThan90Days_IsBlocked()
    {
        string clientId = "delete-recent-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Recently Disabled Client", enabled: true));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            // Disable via the service so admin:disabledAt is stamped with "now".
            await service.ToggleClientStatusAsync(ClientId.Create(clientId));

            ClientDetailsModel? details = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(details);
            Assert.False(details!.Enabled);
            Assert.False(details.CanDelete);

            ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create(clientId));

            Assert.False(result.Success);
            Assert.Contains("90-day retention rule", result.ErrorMessage);

            ClientDetailsModel? stillExists = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(stillExists);
        });
    }

    [Fact]
    public async Task DeleteClientAsync_DisabledAtLeast90Days_Succeeds()
    {
        string clientId = "delete-eligible-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Long Disabled Client", enabled: false));

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client entity =
                await configDb.Clients.SingleAsync(c => c.ClientId == clientId);
            configDb.Set<ClientProperty>().Add(new ClientProperty
            {
                ClientId = entity.Id,
                Key = "admin:disabledAt",
                Value = DateTime.UtcNow.AddDays(-91).ToString("O")
            });
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();

            ClientDetailsModel? details = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.NotNull(details);
            Assert.True(details!.CanDelete);

            ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create(clientId));
            Assert.True(result.Success);

            ClientDetailsModel? afterDelete = await service.GetClientDetailsAsync(ClientId.Create(clientId));
            Assert.Null(afterDelete);
        });
    }

    [Fact]
    public async Task DeleteClientAsync_NonExistentClient_ReturnsFailure()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create("non-existent-client-id-xyz"));
            Assert.False(result.Success);
        });
    }

    [Fact]
    public async Task ToggleClientStatusAsync_DisableThenEnable_ClearsDisabledAtTracking()
    {
        string clientId = "toggle-disabledat-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Toggle Tracking Client", enabled: true));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();

            await service.ToggleClientStatusAsync(ClientId.Create(clientId));

            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);
            Assert.Contains(entity.Properties, p => p.Key == "admin:disabledAt");

            await service.ToggleClientStatusAsync(ClientId.Create(clientId));

            Duende.IdentityServer.EntityFramework.Entities.Client entityAfterReEnable = await configDb.Clients
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);
            Assert.DoesNotContain(entityAfterReEnable.Properties, p => p.Key == "admin:disabledAt");
        });
    }

    [Fact]
    public async Task GetClientDetailsAsync_ProjectsCountsAndDisabledAtInThreeReadCommands()
    {
        string clientId = "projected-details-" + Guid.NewGuid().ToString("N");
        Client model = MakeClient(clientId, "Projected Details Client", enabled: false);
        model.AllowedCorsOrigins = new List<string> { "https://localhost:5001" };
        model.Properties = new Dictionary<string, string>
        {
            [ClientDetailsService.DisabledAtPropertyKey] = DateTime.UtcNow.AddDays(-91).ToString("O"),
            ["custom:unrelated"] = "should-not-transfer"
        };
        await SeedAsync(model);

        _factory.ConfigurationCommands.Reset();

        ClientDetailsModel? details = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            details = await service.GetClientDetailsAsync(ClientId.Create(clientId));
        });

        Assert.NotNull(details);
        Assert.Equal(clientId, details!.ClientId);
        Assert.Equal("Projected Details Client", details.ClientName);
        Assert.Equal("SPA with BFF", details.ClientType);
        Assert.Equal("authorization_code", details.AllowedGrantTypes);
        Assert.Equal(2, details.RedirectUrisCount);
        Assert.Equal(1, details.CorsOriginsCount);
        Assert.Equal(1, details.SecretsCount);
        Assert.Equal(3, details.AllowedScopesCount);
        Assert.Equal(new[] { "openid", "profile", "coop.market.api" }, details.AllowedScopes);
        Assert.True(details.CanDelete);
        Assert.Null(details.DeleteBlockReason);

        Assert.Equal(3, _factory.ConfigurationCommands.ReadCount);

        string[] selectCommands = _factory.ConfigurationCommands.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(3, selectCommands.Length);

        string rootSql = selectCommands[0];
        Assert.Contains("COUNT(*)", rootSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ClientRedirectUris", rootSql, StringComparison.Ordinal);
        Assert.Contains("ClientCorsOrigins", rootSql, StringComparison.Ordinal);
        Assert.Contains("ClientSecrets", rootSql, StringComparison.Ordinal);
        Assert.Contains("ClientProperties", rootSql, StringComparison.Ordinal);
        Assert.Contains("admin:disabledAt", rootSql, StringComparison.Ordinal);

        foreach (string childSql in selectCommands.Skip(1))
        {
            Assert.DoesNotContain("ClientRedirectUris", childSql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientCorsOrigins", childSql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientSecrets", childSql, StringComparison.Ordinal);
            Assert.DoesNotContain("ClientProperties", childSql, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task GetClientBasicsAsync_ExistingClient_ReturnsBasicsInSingleReadCommand()
    {
        string clientId = "projected-basics-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "Basics Client", "Basics description"));

        _factory.ConfigurationCommands.Reset();

        ClientBasicsModel? basics = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            basics = await service.GetClientBasicsAsync(ClientId.Create(clientId));
        });

        Assert.NotNull(basics);
        Assert.Equal(clientId, basics!.ClientId);
        Assert.Equal("Basics Client", basics.ClientName);
        Assert.Equal("Basics description", basics.Description);

        Assert.Equal(1, _factory.ConfigurationCommands.ReadCount);
        string sql = Assert.Single(_factory.ConfigurationCommands.Commands,
            c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("ClientRedirectUris", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientCorsOrigins", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientProperties", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetClientBasicsAsync_BlankClientName_FallsBackToClientId()
    {
        string clientId = "basics-blank-name-" + Guid.NewGuid().ToString("N");
        await SeedAsync(MakeClient(clientId, "   ", "Fallback description"));

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ClientBasicsModel? basics = await service.GetClientBasicsAsync(ClientId.Create(clientId));

            Assert.NotNull(basics);
            Assert.Equal(clientId, basics!.ClientName);
            Assert.Equal("Fallback description", basics.Description);
        });
    }

    [Fact]
    public async Task GetClientBasicsAsync_NonExistentClient_ReturnsNull()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ClientBasicsModel? basics =
                await service.GetClientBasicsAsync(ClientId.Create("non-existent-basics-client-xyz"));
            Assert.Null(basics);
        });
    }

    [Fact]
    public async Task ToggleClientStatusAsync_UsesSplitQueriesAndFiltersDisabledAtProperty()
    {
        string clientId = "toggle-split-" + Guid.NewGuid().ToString("N");
        Client model = MakeClient(clientId, "Toggle Split Client", enabled: true);
        model.AllowedCorsOrigins = Enumerable.Range(0, 10)
            .Select(i => $"https://origin-{i}.example.test")
            .ToList();
        model.Properties = Enumerable.Range(0, 10)
            .ToDictionary(i => $"custom:prop{i}", i => $"value-{i}");
        await SeedAsync(model);

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            bool disabled = await service.ToggleClientStatusAsync(ClientId.Create(clientId));
            Assert.True(disabled);
        });

        AssertSplitLifecycleQueries(_factory.ConfigurationCommands, expectedPropertiesRows: 0, expectedCorsRows: 10);

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .AsNoTracking()
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.False(entity.Enabled);
            Assert.Equal(11, entity.Properties.Count);
            Assert.Contains(entity.Properties, p => p.Key == ClientDetailsService.DisabledAtPropertyKey);
            for (int i = 0; i < 10; i++)
                Assert.Contains(entity.Properties, p => p.Key == $"custom:prop{i}" && p.Value == $"value-{i}");
        });

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            bool reEnabled = await service.ToggleClientStatusAsync(ClientId.Create(clientId));
            Assert.True(reEnabled);
        });

        AssertSplitLifecycleQueries(_factory.ConfigurationCommands, expectedPropertiesRows: 1, expectedCorsRows: 10);

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client entity = await configDb.Clients
                .AsNoTracking()
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.True(entity.Enabled);
            Assert.Equal(10, entity.Properties.Count);
            Assert.DoesNotContain(entity.Properties, p => p.Key == ClientDetailsService.DisabledAtPropertyKey);
            for (int i = 0; i < 10; i++)
                Assert.Contains(entity.Properties, p => p.Key == $"custom:prop{i}" && p.Value == $"value-{i}");
        });
    }

    [Fact]
    public async Task DeleteClientAsync_UsesSplitQueriesAndFiltersDisabledAtProperty()
    {
        string clientId = "delete-split-" + Guid.NewGuid().ToString("N");
        Client model = MakeClient(clientId, "Delete Split Client", enabled: false);
        model.AllowedCorsOrigins = Enumerable.Range(0, 10)
            .Select(i => $"https://delete-origin-{i}.example.test")
            .ToList();
        model.Properties = Enumerable.Range(1, 9)
            .ToDictionary(i => $"custom:prop{i}", i => $"value-{i}");
        model.Properties[ClientDetailsService.DisabledAtPropertyKey] =
            DateTime.UtcNow.AddDays(-91).ToString("O");
        await SeedAsync(model);

        int entityId = 0;
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            entityId = await configDb.Clients
                .Where(c => c.ClientId == clientId)
                .Select(c => c.Id)
                .SingleAsync();
        });

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            ClientDeleteResult result = await service.DeleteClientAsync(ClientId.Create(clientId));
            Assert.True(result.Success, result.ErrorMessage);
        });

        AssertSplitLifecycleQueries(_factory.ConfigurationCommands, expectedPropertiesRows: 1, expectedCorsRows: 10);

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            Assert.False(await configDb.Clients.AnyAsync(c => c.ClientId == clientId));
            Assert.Equal(0, await configDb.Set<ClientProperty>().CountAsync(p => p.ClientId == entityId));
            Assert.Equal(0, await configDb.Set<ClientCorsOrigin>().CountAsync(o => o.ClientId == entityId));
        });
    }

    private static void AssertSplitLifecycleQueries(
        ConfigurationDbCommandCounter counter,
        int expectedPropertiesRows,
        int expectedCorsRows)
    {
        string[] selectCommands = counter.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        IReadOnlyList<int> rowCounts = counter.SelectRowCounts;

        Assert.True(
            counter.ReadCount == 3 && selectCommands.Length == 3,
            $"Expected 3 SELECT commands, got {selectCommands.Length} with row counts [{string.Join(", ", rowCounts)}].\nSQL:\n{string.Join("\n---\n", selectCommands)}");

        string rootSql = selectCommands[0];
        Assert.DoesNotContain("ClientProperties", rootSql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientCorsOrigins", rootSql, StringComparison.Ordinal);
        Assert.Equal(1, rowCounts[0]);

        int propertiesIndex = Array.FindIndex(selectCommands,
            sql => sql.Contains("ClientProperties", StringComparison.Ordinal));
        Assert.True(propertiesIndex > 0, "Expected a dedicated SELECT for ClientProperties.");
        Assert.DoesNotContain("ClientCorsOrigins", selectCommands[propertiesIndex], StringComparison.Ordinal);
        Assert.Contains(ClientDetailsService.DisabledAtPropertyKey, selectCommands[propertiesIndex],
            StringComparison.Ordinal);
        Assert.Equal(expectedPropertiesRows, rowCounts[propertiesIndex]);

        int corsIndex = Array.FindIndex(selectCommands,
            sql => sql.Contains("ClientCorsOrigins", StringComparison.Ordinal));
        Assert.True(corsIndex > 0, "Expected a dedicated SELECT for ClientCorsOrigins.");
        Assert.NotEqual(propertiesIndex, corsIndex);
        Assert.DoesNotContain("ClientProperties", selectCommands[corsIndex], StringComparison.Ordinal);
        Assert.Equal(expectedCorsRows, rowCounts[corsIndex]);
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_ExistingClient_UsesSingleReadCommandAndPreservesChildCollections()
    {
        string clientId = "basics-single-read-" + Guid.NewGuid().ToString("N");
        Client model = MakeClient(clientId, "Original Basics Name", "Original Basics Description");
        model.PostLogoutRedirectUris = new List<string> { "https://localhost:5001/signout-callback-oidc" };
        model.AllowedCorsOrigins = new List<string> { "https://localhost:5001" };
        model.Properties = new Dictionary<string, string> { ["custom:tag"] = "keep-me" };
        await SeedAsync(model);

        _factory.ConfigurationCommands.Reset();

        AdminMutationResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            result = await service.UpdateClientBasicsAsync(
                ClientId.Create(clientId),
                "Updated Basics Name",
                "Updated Basics Description");
        });

        Assert.True(result.Succeeded, result.ErrorMessage);
        Assert.Equal(1, _factory.ConfigurationCommands.ReadCount);
        string sql = Assert.Single(_factory.ConfigurationCommands.Commands,
            c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain("ClientScopes", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientCorsOrigins", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientPostLogoutRedirectUris", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ClientClaims\"", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientIdPRestrictions", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientProperties", sql, StringComparison.Ordinal);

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
                .Include(c => c.Properties)
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal("Updated Basics Name", persisted.ClientName);
            Assert.Equal("Updated Basics Description", persisted.Description);
            Assert.Equal(new[] { "authorization_code" }, persisted.AllowedGrantTypes.Select(g => g.GrantType));
            Assert.Equal(2, persisted.RedirectUris.Count);
            Assert.Single(persisted.PostLogoutRedirectUris);
            Assert.Single(persisted.AllowedCorsOrigins);
            Assert.Equal(3, persisted.AllowedScopes.Count);
            Assert.Single(persisted.ClientSecrets);
            Assert.Contains(persisted.Properties, p => p.Key == "custom:tag" && p.Value == "keep-me");
        });
    }

    [Fact]
    public async Task UpdateClientBasicsAsync_InvalidDuendeConfiguration_PreservesErrorWithoutMutating()
    {
        string clientId = "basics-invalid-config-" + Guid.NewGuid().ToString("N");
        Client model = MakeClient(clientId, "Original Invalid Name", "Original Invalid Description",
            requireClientSecret: true);
        model.ClientSecrets = new List<Secret>();
        await SeedAsync(model);

        _factory.ConfigurationCommands.Reset();

        AdminMutationResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService service = sp.GetRequiredService<IClientOverviewService>();
            result = await service.UpdateClientBasicsAsync(
                ClientId.Create(clientId),
                "Should Not Persist",
                "Should Not Persist Description");
        });

        Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
        Assert.True(result.Errors.ContainsKey("Input.ClientName"));
        Assert.Equal(1, _factory.ConfigurationCommands.ReadCount);
        Assert.DoesNotContain(_factory.ConfigurationCommands.Commands,
            c => c.TrimStart().StartsWith("UPDATE", StringComparison.OrdinalIgnoreCase));

        await _factory.RunInScopeAsync(async sp =>
        {
            Duende.IdentityServer.EntityFramework.Entities.Client persisted = await sp
                .GetRequiredService<ConfigurationDbContext>().Clients
                .AsNoTracking()
                .SingleAsync(c => c.ClientId == clientId);

            Assert.Equal("Original Invalid Name", persisted.ClientName);
            Assert.Equal("Original Invalid Description", persisted.Description);
        });
    }
}