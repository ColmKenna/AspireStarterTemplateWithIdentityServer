using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Client = Duende.IdentityServer.Models.Client;
using IdentityResource = Duende.IdentityServer.Models.IdentityResource;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientCreateServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientCreateServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedIdentityScopesAsync()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            if (!await db.IdentityResources.AnyAsync(resource => resource.Name == "openid"))
            {
                db.IdentityResources.Add(new IdentityResource("openid", new[] { "sub" }).ToEntity());
                db.IdentityResources.Add(new IdentityResource("profile", new[] { "name" }).ToEntity());
                await db.SaveChangesAsync();
            }
        });
    }

    [Fact]
    public async Task Should_CreateClient_WithPresetDefaults_AndGenerateHashedSecret()
    {
        await SeedIdentityScopesAsync();
        string clientId = $"test-web-{Guid.NewGuid():N}";
        var input = new ClientCreateInputModel
        {
            ClientId = clientId,
            ClientName = "Test Web Client",
            Description = "Web Application Preset Test",
            SelectedPreset = "web",
            RequirePkce = true,
            RequireClientSecret = true,
            GrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
            PostLogoutRedirectUris = new List<string> { "https://localhost:5001/signout-callback-oidc" },
            CorsOrigins = new List<string>(),
            AllowedScopes = new List<string> { "openid", "profile" }
        };

        ClientCreateResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            result = await service.CreateClientAsync(input);
        });

        Assert.True(result.Success);
        Assert.Equal(clientId, result.ClientId);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        // Verify entity in database
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client? client = await db.Clients
                .Include(c => c.AllowedGrantTypes)
                .Include(c => c.RedirectUris)
                .Include(c => c.PostLogoutRedirectUris)
                .Include(c => c.ClientSecrets)
                .Include(c => c.AllowedScopes)
                .FirstOrDefaultAsync(c => c.ClientId == clientId);

            Assert.NotNull(client);
            Assert.Equal("Test Web Client", client.ClientName);
            Assert.True(client.RequirePkce);
            Assert.True(client.RequireClientSecret);
            Assert.Contains(client.AllowedGrantTypes, g => g.GrantType == "authorization_code");
            Assert.Contains(client.RedirectUris, r => r.RedirectUri == "https://localhost:5001/signin-oidc");
            Assert.Contains(client.AllowedScopes, s => s.Scope == "openid");

            Assert.Single(client.ClientSecrets);
            // Secret in DB must be hashed, not plaintext
            Assert.NotEqual(result.PlaintextSecret, client.ClientSecrets.First().Value);
        });
    }

    [Fact]
    public async Task Should_FailCreation_When_ClientIdAlreadyExists()
    {
        string clientId = $"dup-client-{Guid.NewGuid():N}";
        var input = new ClientCreateInputModel
        {
            ClientId = clientId,
            ClientName = "Initial Client",
            SelectedPreset = "m2m",
            RequirePkce = false,
            RequireClientSecret = true,
            GrantTypes = new List<string> { "client_credentials" }
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult initialResult = await service.CreateClientAsync(input);
            Assert.True(initialResult.Success);
        });

        // Attempt duplicate creation
        ClientCreateResult dupResult = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            dupResult = await service.CreateClientAsync(input);
        });

        Assert.False(dupResult.Success);
        Assert.Contains("already exists", dupResult.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_CreatePublicClient_WithoutSecret_When_RequireSecretIsFalse()
    {
        await SeedIdentityScopesAsync();
        string clientId = $"test-spa-{Guid.NewGuid():N}";
        var input = new ClientCreateInputModel
        {
            ClientId = clientId,
            ClientName = "SPA Client Public",
            SelectedPreset = "spa-nobff",
            RequirePkce = true,
            RequireClientSecret = false,
            GrantTypes = new List<string> { "authorization_code" },
            RedirectUris = new List<string> { "https://localhost:3000/callback" },
            CorsOrigins = new List<string> { "https://localhost:3000" }
        };

        ClientCreateResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            result = await service.CreateClientAsync(input);
        });

        Assert.True(result.Success);
        Assert.Null(result.PlaintextSecret);

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client? client = await db.Clients
                .Include(c => c.ClientSecrets)
                .Include(c => c.AllowedCorsOrigins)
                .FirstOrDefaultAsync(c => c.ClientId == clientId);

            Assert.NotNull(client);
            Assert.False(client.RequireClientSecret);
            Assert.Empty(client.ClientSecrets);
            Assert.Contains(client.AllowedCorsOrigins, o => o.Origin == "https://localhost:3000");
        });
    }

    [Fact]
    public async Task Should_PersistSelectedPresetAsClientProperty_When_ClientCreated()
    {
        string clientId = $"test-preset-{Guid.NewGuid():N}";
        var input = new ClientCreateInputModel
        {
            ClientId = clientId,
            ClientName = "Preset Tracking Client",
            SelectedPreset = "m2m",
            RequirePkce = false,
            RequireClientSecret = true,
            GrantTypes = new List<string> { "client_credentials" }
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(input);
            Assert.True(result.Success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client? client = await db.Clients
                .Include(c => c.Properties)
                .FirstOrDefaultAsync(c => c.ClientId == clientId);

            Assert.NotNull(client);
            ClientProperty? presetProperty =
                client!.Properties.FirstOrDefault(p => p.Key == ClientCreateService.PresetPropertyKey);
            Assert.NotNull(presetProperty);
            Assert.Equal("m2m", presetProperty!.Value);
        });
    }

    [Fact]
    public async Task CloneClientAsync_CopiesConfigurationButGeneratesANewSecret()
    {
        await SeedIdentityScopesAsync();
        string tag = Guid.NewGuid().ToString("N");
        string sourceClientId = $"clone-source-{tag}";
        string clonedClientId = $"clone-target-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = sourceClientId,
                ClientName = "Source client",
                Description = "Source description",
                Enabled = false,
                RequirePkce = true,
                RequireClientSecret = true,
                AccessTokenLifetime = 1234,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string>
                {
                    "https://source.example/signin",
                    "https://source.example/signin-secondary"
                },
                PostLogoutRedirectUris = new List<string>
                {
                    "https://source.example/signout",
                    "https://source.example/signout-secondary"
                },
                AllowedCorsOrigins = new List<string>
                {
                    "https://source.example",
                    "https://source-secondary.example"
                },
                AllowedScopes = new List<string> { "openid", "profile" },
                Properties = new Dictionary<string, string>
                {
                    ["source-property"] = "source-value",
                    ["source-property-secondary"] = "source-value-secondary"
                }
            }.ToEntity());
            await db.SaveChangesAsync();
        });

        ClientCreateResult result = default!;
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            result = await service.CloneClientAsync(sourceClientId, new ClientCreateInputModel
            {
                ClientId = clonedClientId,
                ClientName = "Cloned client",
                Description = "Cloned description"
            });
        });

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(clonedClientId, result.ClientId);
        Assert.False(string.IsNullOrWhiteSpace(result.PlaintextSecret));

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client clone = await db.Clients
                .AsNoTracking()
                .Include(client => client.AllowedGrantTypes)
                .Include(client => client.RedirectUris)
                .Include(client => client.PostLogoutRedirectUris)
                .Include(client => client.AllowedCorsOrigins)
                .Include(client => client.AllowedScopes)
                .Include(client => client.Properties)
                .Include(client => client.ClientSecrets)
                .SingleAsync(client => client.ClientId == clonedClientId);

            Assert.Equal("Cloned client", clone.ClientName);
            Assert.Equal("Cloned description", clone.Description);
            Assert.False(clone.Enabled);
            Assert.True(clone.RequirePkce);
            Assert.True(clone.RequireClientSecret);
            Assert.Equal(1234, clone.AccessTokenLifetime);
            Assert.Equal("authorization_code", Assert.Single(clone.AllowedGrantTypes).GrantType);
            Assert.Equal(
                new[] { "https://source.example/signin", "https://source.example/signin-secondary" },
                clone.RedirectUris.Select(uri => uri.RedirectUri).OrderBy(uri => uri));
            Assert.Equal(
                new[] { "https://source.example/signout", "https://source.example/signout-secondary" },
                clone.PostLogoutRedirectUris.Select(uri => uri.PostLogoutRedirectUri).OrderBy(uri => uri));
            Assert.Equal(
                new[] { "https://source-secondary.example", "https://source.example" },
                clone.AllowedCorsOrigins.Select(origin => origin.Origin).OrderBy(origin => origin));
            Assert.Equal(new[] { "openid", "profile" },
                clone.AllowedScopes.Select(scope => scope.Scope).OrderBy(scope => scope));
            Assert.Equal(
                new[]
                {
                    new KeyValuePair<string, string>("source-property", "source-value"),
                    new KeyValuePair<string, string>("source-property-secondary", "source-value-secondary")
                },
                clone.Properties
                    .OrderBy(property => property.Key)
                    .Select(property => new KeyValuePair<string, string>(property.Key, property.Value)));
            Assert.NotEqual(result.PlaintextSecret, Assert.Single(clone.ClientSecrets).Value);
        });
    }

    [Fact]
    public async Task CloneClientAsync_UsesAdditiveSplitQueries_When_SourceHasMultipleCollections()
    {
        await SeedIdentityScopesAsync();
        var tag = Guid.NewGuid().ToString("N");
        var sourceClientId = $"clone-query-source-{tag}";
        var clonedClientId = $"clone-query-target-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = sourceClientId,
                ClientName = "Query source",
                RequirePkce = true,
                RequireClientSecret = false,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://query.example/signin" },
                PostLogoutRedirectUris = new List<string> { "https://query.example/signout" },
                AllowedCorsOrigins = new List<string> { "https://query.example" },
                AllowedScopes = new List<string> { "openid", "profile" },
                Properties = new Dictionary<string, string> { ["query-property"] = "query-value" }
            }.ToEntity());
            await db.SaveChangesAsync();
        });

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IClientCreateService>();
            var result = await service.CloneClientAsync(sourceClientId, new ClientCreateInputModel
            {
                ClientId = clonedClientId,
                ClientName = "Query clone"
            });

            Assert.True(result.Success, result.ErrorMessage);
        });

        Assert.Equal(8, _factory.ConfigurationCommands.ReadCount);
    }

    [Fact]
    public async Task CloneClientAsync_MissingSource_ReturnsNotFoundResult()
    {
        string targetClientId = $"clone-missing-target-{Guid.NewGuid():N}";

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CloneClientAsync("missing-source", new ClientCreateInputModel
            {
                ClientId = targetClientId,
                ClientName = "Target client"
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
            Assert.Equal("Source client not found.", result.ErrorMessage);
        });
    }

    [Fact]
    public async Task ClonePage_ValidPost_ExecutesEightReadCommandsWithoutPrefetch()
    {
        await SeedIdentityScopesAsync();
        string tag = Guid.NewGuid().ToString("N");
        string sourceClientId = $"clone-page-source-{tag}";
        string clonedClientId = $"clone-page-target-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = sourceClientId,
                ClientName = "Clone Page Source",
                Description = "Clone page description",
                RequirePkce = true,
                RequireClientSecret = false,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://clonepage.example/signin" },
                PostLogoutRedirectUris = new List<string> { "https://clonepage.example/signout" },
                AllowedCorsOrigins = new List<string> { "https://clonepage.example" },
                AllowedScopes = new List<string> { "openid", "profile" },
                Properties = new Dictionary<string, string> { ["clone-prop"] = "clone-value" }
            }.ToEntity());
            await db.SaveChangesAsync();
        });

        using HttpClient httpClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        _factory.ConfigurationCommands.Reset();
        HttpResponseMessage getResponse = await httpClient.GetAsync($"/Admin/Clients/Clone/{sourceClientId}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.Equal(1, _factory.ConfigurationCommands.ReadCount);

        string html = await getResponse.Content.ReadAsStringAsync();
        IBrowsingContext browsingContext = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await browsingContext.OpenAsync(req => req.Content(html));
        var tokenInput = document.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);
        string? antiforgeryCookie = getResponse.Headers.GetValues("Set-Cookie")
            .FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        Assert.NotNull(antiforgeryCookie);

        var formValues = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = tokenInput!.Value,
            ["Input.ClientId"] = clonedClientId,
            ["Input.ClientName"] = "Cloned Via Page",
            ["Input.Description"] = "Cloned description"
        };

        var postRequest = new HttpRequestMessage(HttpMethod.Post, $"/Admin/Clients/Clone/{sourceClientId}")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        postRequest.Headers.Add("Cookie", antiforgeryCookie!);

        _factory.ConfigurationCommands.Reset();
        HttpResponseMessage postResponse = await httpClient.SendAsync(postRequest);
        Assert.Equal(HttpStatusCode.Redirect, postResponse.StatusCode);
        Assert.Equal(8, _factory.ConfigurationCommands.ReadCount);

        var missingPostRequest = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Clone/missing-source-page")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = tokenInput.Value,
                ["Input.ClientId"] = $"clone-missing-page-{tag}",
                ["Input.ClientName"] = "Missing Source Clone"
            })
        };
        missingPostRequest.Headers.Add("Cookie", antiforgeryCookie);

        HttpResponseMessage missingResponse = await httpClient.SendAsync(missingPostRequest);
        Assert.Equal(HttpStatusCode.NotFound, missingResponse.StatusCode);
    }

    [Fact]
    public async Task CloneClientAsync_ExistingTarget_ReturnsConflictWithoutReplacingIt()
    {
        string tag = Guid.NewGuid().ToString("N");
        string sourceClientId = $"clone-duplicate-source-{tag}";
        string targetClientId = $"clone-duplicate-target-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.AddRange(
                new Client { ClientId = sourceClientId, ClientName = "Source", RequireClientSecret = false }.ToEntity(),
                new Client { ClientId = targetClientId, ClientName = "Existing target", RequireClientSecret = false }
                    .ToEntity());
            await db.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CloneClientAsync(sourceClientId, new ClientCreateInputModel
            {
                ClientId = targetClientId,
                ClientName = "Replacement target"
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.Conflict, result.Status);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            Duende.IdentityServer.EntityFramework.Entities.Client target =
                await db.Clients.AsNoTracking().SingleAsync(client => client.ClientId == targetClientId);
            Assert.Equal("Existing target", target.ClientName);
        });
    }

    [Fact]
    public async Task CreateClientAsync_UsesTargetedSqlWhereInPredicates_ForIdentityAndApiScopes()
    {
        await SeedIdentityScopesAsync();
        string tag = Guid.NewGuid().ToString("N");
        string apiScope1 = $"{tag}.api.read";
        string apiScope2 = $"{tag}.api.write";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.ApiScopes.Add(new Duende.IdentityServer.Models.ApiScope(apiScope1, "Read").ToEntity());
            db.ApiScopes.Add(new Duende.IdentityServer.Models.ApiScope(apiScope2, "Write").ToEntity());
            await db.SaveChangesAsync();
        });

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = $"targeted-create-{tag}",
                ClientName = "Targeted Create Client",
                SelectedPreset = "web",
                RequirePkce = true,
                RequireClientSecret = false,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
                AllowedScopes = new List<string> { "openid", apiScope1, apiScope2 }
            });

            Assert.True(result.Success, result.ErrorMessage);
        });

        string[] identityQueries = _factory.ConfigurationCommands.Commands
            .Where(cmd => cmd.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)
                          && cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        string[] apiScopeQueries = _factory.ConfigurationCommands.Commands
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
    public async Task CreateClientAsync_M2MWithEmptyScopes_SkipsAllScopeQueries()
    {
        await SeedIdentityScopesAsync();
        string clientId = $"m2m-empty-scopes-{Guid.NewGuid():N}";

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = clientId,
                ClientName = "M2M Empty Scopes",
                SelectedPreset = "m2m",
                RequirePkce = false,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "client_credentials" },
                AllowedScopes = new List<string>()
            });

            Assert.True(result.Success, result.ErrorMessage);
        });

        Assert.DoesNotContain(
            _factory.ConfigurationCommands.Commands,
            cmd => cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            _factory.ConfigurationCommands.Commands,
            cmd => cmd.Contains("ApiScopes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateClientAsync_OverlongScope_SkipsAllScopeQueries()
    {
        await SeedIdentityScopesAsync();
        string clientId = $"overlong-scope-{Guid.NewGuid():N}";

        _factory.ConfigurationCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = clientId,
                ClientName = "Overlong Scope Client",
                SelectedPreset = "web",
                RequirePkce = true,
                RequireClientSecret = false,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
                AllowedScopes = new List<string> { new('s', ValidationConstants.MaxScopeNameLength + 1) }
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("AllowedScopes"));
        });

        Assert.DoesNotContain(
            _factory.ConfigurationCommands.Commands,
            cmd => cmd.Contains("IdentityResources", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            _factory.ConfigurationCommands.Commands,
            cmd => cmd.Contains("ApiScopes", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateClientAsync_ScopeLookupIsOrdinalCaseSensitive_AndAggregatesValidationErrors()
    {
        await SeedIdentityScopesAsync();

        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = string.Empty,
                ClientName = "Case Sensitive Create Client",
                SelectedPreset = "web",
                RequirePkce = true,
                RequireClientSecret = false,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
                AllowedScopes = new List<string> { "OPENID" }
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.ContainsKey("ClientId"));
            Assert.True(result.Errors.TryGetValue("AllowedScopes", out string[]? scopeErrors));
            Assert.Contains("Scope 'OPENID' is not a valid API scope or identity resource.", scopeErrors!);
        });
    }

    [Fact]
    public async Task CreateClientAsync_NonM2MWithEmptyScopesAndMissingOpenId_ReturnsExactError()
    {
        using var isolatedFactory = new AdminWebFactory();
        string clientId = $"missing-openid-create-{Guid.NewGuid():N}";

        await isolatedFactory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = clientId,
                ClientName = "Missing OpenId Create Client",
                SelectedPreset = "web",
                RequirePkce = true,
                RequireClientSecret = false,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
                AllowedScopes = new List<string>()
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.TryGetValue("AllowedScopes", out string[]? scopeErrors));
            Assert.Contains("The required 'openid' identity resource is not configured.", scopeErrors!);
        });
    }

    [Fact]
    public async Task CreateAndCloneClientAsync_UsesInjectedTimeProviderForInitialSecretCreatedTimestamp()
    {
        await SeedIdentityScopesAsync();
        string tag = Guid.NewGuid().ToString("N");
        string createdClientId = $"time-create-{tag}";
        string clonedClientId = $"time-clone-{tag}";
        var createdAt = new DateTimeOffset(2026, 11, 2, 8, 15, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(createdAt);

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            var service = new ClientCreateService(
                db,
                sp.GetRequiredService<IAuditWriter>(),
                sp.GetRequiredService<IClientConfigurationValidator>(),
                sp.GetRequiredService<IConfigurationStoreCacheInvalidator>(),
                fakeTime);

            ClientCreateResult createResult = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = createdClientId,
                ClientName = "Time Create Client",
                SelectedPreset = "web",
                RequirePkce = true,
                RequireClientSecret = true,
                GrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://localhost:5001/signin-oidc" },
                AllowedScopes = new List<string> { "openid", "profile" }
            });
            Assert.True(createResult.Success);

            fakeTime.Advance(TimeSpan.FromHours(3));
            DateTimeOffset clonedAt = fakeTime.GetUtcNow();

            ClientCreateResult cloneResult = await service.CloneClientAsync(createdClientId, new ClientCreateInputModel
            {
                ClientId = clonedClientId,
                ClientName = "Time Clone Client"
            });
            Assert.True(cloneResult.Success);

            Duende.IdentityServer.EntityFramework.Entities.Client createdEntity = await db.Clients
                .AsNoTracking()
                .Include(c => c.ClientSecrets)
                .SingleAsync(c => c.ClientId == createdClientId);
            Duende.IdentityServer.EntityFramework.Entities.Client clonedEntity = await db.Clients
                .AsNoTracking()
                .Include(c => c.ClientSecrets)
                .SingleAsync(c => c.ClientId == clonedClientId);

            Assert.Equal(createdAt.UtcDateTime, Assert.Single(createdEntity.ClientSecrets).Created);
            Assert.Equal(clonedAt.UtcDateTime, Assert.Single(clonedEntity.ClientSecrets).Created);
        });
    }

    public static TheoryData<string, string, string?, string, string> BasicFieldValidationCases => new()
    {
        { new string('i', ValidationConstants.MaxClientIdLength + 1), "Name", null, "ClientId",
            $"Client ID cannot exceed {ValidationConstants.MaxClientIdLength} characters." },
        { "valid-id", "   ", null, "ClientName", "Client Name is required." },
        { "valid-id", new string('n', ValidationConstants.MaxNameLength + 1), null, "ClientName",
            $"Client Name cannot exceed {ValidationConstants.MaxNameLength} characters." },
        { "valid-id", "Name", new string('d', ValidationConstants.MaxDescriptionLength + 1), "Description",
            $"Description cannot exceed {ValidationConstants.MaxDescriptionLength} characters." }
    };

    [Theory]
    [MemberData(nameof(BasicFieldValidationCases))]
    public async Task CreateClientAsync_InvalidBasicField_ReportsErrorUnderInputPropertyName(
        string clientId, string clientName, string? description, string expectedKey, string expectedMessage)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService service = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult result = await service.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = clientId,
                ClientName = clientName,
                Description = description,
                RequireClientSecret = false,
                GrantTypes = ["client_credentials"]
            });

            Assert.False(result.Success);
            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.True(result.Errors.TryGetValue(expectedKey, out string[]? messages));
            Assert.Contains(expectedMessage, messages!);
        });
    }
}