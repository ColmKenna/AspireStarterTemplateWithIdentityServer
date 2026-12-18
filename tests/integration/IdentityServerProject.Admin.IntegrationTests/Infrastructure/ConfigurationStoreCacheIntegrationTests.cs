using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class ConfigurationStoreCacheIntegrationTests
{
    private const string InitialSecret = "initial-cache-test-secret";

    [Fact]
    public async Task RepeatedDiscoveryTokenAuthorizeAndCorsRequests_TriggerZeroConfigurationDbReadsAfterWarmup()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "m2m-cache-client", "spa-cache-client", "https://spa.example.test", "api.read");

        using HttpClient http = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // 1. OIDC discovery: cold hits ConfigurationDbContext, warm triggers 0 SQL reads and identical payload.
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage coldDiscovery = await http.GetAsync("/.well-known/openid-configuration");
        string coldDiscoveryBody = await coldDiscovery.Content.ReadAsStringAsync();
        int coldDiscoveryReads = factory.ConfigurationCommands.ReadCount;

        Assert.Equal(HttpStatusCode.OK, coldDiscovery.StatusCode);
        Assert.True(coldDiscoveryReads > 0, $"Expected cold discovery to query ConfigurationDbContext, got {coldDiscoveryReads} reads.");

        factory.ConfigurationCommands.Reset();
        HttpResponseMessage warmDiscovery = await http.GetAsync("/.well-known/openid-configuration");
        string warmDiscoveryBody = await warmDiscovery.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, warmDiscovery.StatusCode);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);
        Assert.Equal(coldDiscoveryBody, warmDiscoveryBody);

        // 2. Token endpoint (client_credentials): cold hits ConfigurationDbContext, warm triggers 0 SQL reads.
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage coldToken = await RequestClientCredentialsTokenAsync(http, "m2m-cache-client", InitialSecret, "api.read");
        int coldTokenReads = factory.ConfigurationCommands.ReadCount;

        Assert.Equal(HttpStatusCode.OK, coldToken.StatusCode);
        Assert.True(coldTokenReads > 0, $"Expected cold token request to query ConfigurationDbContext, got {coldTokenReads} reads.");

        factory.ConfigurationCommands.Reset();
        HttpResponseMessage warmToken = await RequestClientCredentialsTokenAsync(http, "m2m-cache-client", InitialSecret, "api.read");

        Assert.Equal(HttpStatusCode.OK, warmToken.StatusCode);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);

        // 3. Authorize endpoint: cold hits ConfigurationDbContext for the interactive client, warm triggers 0 SQL reads.
        const string authorizePath =
            "/connect/authorize?client_id=spa-cache-client&response_type=code&scope=openid&redirect_uri=https%3A%2F%2Fspa.example.test%2Fcallback&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256&prompt=none";

        factory.ConfigurationCommands.Reset();
        HttpResponseMessage coldAuthorize = await http.GetAsync(authorizePath);
        int coldAuthorizeReads = factory.ConfigurationCommands.ReadCount;

        Assert.Equal(HttpStatusCode.SeeOther, coldAuthorize.StatusCode);
        Assert.NotNull(coldAuthorize.Headers.Location);
        Assert.Contains("error=login_required", coldAuthorize.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.True(coldAuthorizeReads > 0, $"Expected cold authorize request to query ConfigurationDbContext, got {coldAuthorizeReads} reads.");

        factory.ConfigurationCommands.Reset();
        HttpResponseMessage warmAuthorize = await http.GetAsync(authorizePath);

        Assert.Equal(HttpStatusCode.SeeOther, warmAuthorize.StatusCode);
        Assert.NotNull(warmAuthorize.Headers.Location);
        Assert.StartsWith("https://spa.example.test/callback?error=login_required", warmAuthorize.Headers.Location.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);

        // 4. CORS preflight: cold hits ConfigurationDbContext, warm triggers 0 SQL reads.
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage coldCors = await SendCorsPreflightAsync(http, "https://spa.example.test");
        int coldCorsReads = factory.ConfigurationCommands.ReadCount;

        Assert.True(coldCors.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? coldOriginValues));
        Assert.Contains("https://spa.example.test", coldOriginValues);
        Assert.True(coldCorsReads > 0, $"Expected cold CORS preflight to query ConfigurationDbContext, got {coldCorsReads} reads.");

        factory.ConfigurationCommands.Reset();
        HttpResponseMessage warmCors = await SendCorsPreflightAsync(http, "https://spa.example.test");

        Assert.True(warmCors.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? warmOriginValues));
        Assert.Contains("https://spa.example.test", warmOriginValues);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);
    }

    [Fact]
    public async Task DisablingClientInAdmin_TakesEffectImmediatelyOnNextTokenRequest()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "disable-client", "spa-unused", "https://unused.example.test", "api.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm cache
        HttpResponseMessage beforeDisable = await RequestClientCredentialsTokenAsync(http, "disable-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, beforeDisable.StatusCode);

        // Confirm cache hit
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage warmHit = await RequestClientCredentialsTokenAsync(http, "disable-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, warmHit.StatusCode);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);

        // Disable client via Admin service
        await factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService overview = sp.GetRequiredService<IClientOverviewService>();
            bool toggled = await overview.ToggleClientStatusAsync(ClientId.Create("disable-client"));
            Assert.True(toggled);
        });

        // Next protocol request must reject immediately without waiting for TTL expiry
        HttpResponseMessage afterDisable = await RequestClientCredentialsTokenAsync(http, "disable-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.BadRequest, afterDisable.StatusCode);
        string body = await afterDisable.Content.ReadAsStringAsync();
        Assert.Contains("invalid_client", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RotatingAndRevokingClientSecretInAdmin_TakesEffectImmediatelyOnNextTokenRequest()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "rotate-client", "spa-unused", "https://unused.example.test", "api.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm cache with initial secret
        HttpResponseMessage initialResponse = await RequestClientCredentialsTokenAsync(http, "rotate-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, initialResponse.StatusCode);

        string newSecret = string.Empty;
        int initialSecretId = 0;

        await factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService secretsService = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretsModel? model = await secretsService.GetClientSecretsAsync(ClientId.Create("rotate-client"));
            Assert.NotNull(model);
            initialSecretId = model.Secrets.Single().Id;

            ClientSecretGenerateResult generated = await secretsService.GenerateClientSecretAsync(
                ClientId.Create("rotate-client"), "Rotated secret");
            Assert.True(generated.Success);
            newSecret = generated.PlaintextSecret!;
        });

        // New secret works immediately
        HttpResponseMessage newSecretResponse = await RequestClientCredentialsTokenAsync(http, "rotate-client", newSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, newSecretResponse.StatusCode);

        // Revoke old secret
        await factory.RunInScopeAsync(async sp =>
        {
            IClientSecretsService secretsService = sp.GetRequiredService<IClientSecretsService>();
            ClientSecretRevokeResult revoked = await secretsService.RevokeClientSecretAsync(
                ClientId.Create("rotate-client"), initialSecretId);
            Assert.True(revoked.Success);
        });

        // Old secret fails immediately, new secret continues to succeed
        HttpResponseMessage revokedResponse = await RequestClientCredentialsTokenAsync(http, "rotate-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.BadRequest, revokedResponse.StatusCode);

        HttpResponseMessage stillValidResponse = await RequestClientCredentialsTokenAsync(http, "rotate-client", newSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, stillValidResponse.StatusCode);
    }

    [Fact]
    public async Task RemovingCorsOriginInAdmin_TakesEffectImmediatelyOnNextCorsRequest()
    {
        using var factory = new AdminWebFactory();
        const string origin = "https://cors-remove.example.test";
        await SeedProtocolFixturesAsync(factory, "m2m-unused", "cors-client", origin, "api.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm CORS cache
        HttpResponseMessage allowedBefore = await SendCorsPreflightAsync(http, origin);
        Assert.True(allowedBefore.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? valuesBefore));
        Assert.Contains(origin, valuesBefore);

        // Confirm cache hit
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage cachedHit = await SendCorsPreflightAsync(http, origin);
        Assert.True(cachedHit.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);

        // Remove CORS origin through Admin authentication service
        await factory.RunInScopeAsync(async sp =>
        {
            IClientAuthenticationService authService = sp.GetRequiredService<IClientAuthenticationService>();
            AdminMutationResult result = await authService.UpdateClientAuthenticationAsync(
                ClientId.Create("cors-client"),
                new ClientAuthenticationInputModel
                {
                    RequirePkce = true,
                    RequireClientSecret = false,
                    GrantTypes = ["authorization_code"],
                    RedirectUris = [$"{origin}/callback"],
                    PostLogoutRedirectUris = [],
                    CorsOrigins = []
                });
            Assert.True(result.Succeeded, result.ErrorMessage);
        });

        // Next CORS preflight must no longer allow the removed origin
        HttpResponseMessage deniedAfter = await SendCorsPreflightAsync(http, origin);
        Assert.False(deniedAfter.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task ModifyingScopesAndResourcesInAdmin_TakesEffectImmediatelyOnDiscoveryAndTokenRequests()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "scope-client", "spa-unused", "https://unused.example.test", "orders.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm resource cache via discovery + token
        List<string> initialScopes = await GetDiscoveryScopesAsync(http);
        Assert.Contains("orders.read", initialScopes);

        HttpResponseMessage tokenBefore = await RequestClientCredentialsTokenAsync(http, "scope-client", InitialSecret, "orders.read");
        Assert.Equal(HttpStatusCode.OK, tokenBefore.StatusCode);

        // Disable API scope via ApiScopeEditorService
        await factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService scopeEditor = sp.GetRequiredService<IApiScopeEditorService>();
            bool updated = await scopeEditor.UpdateBasicsAsync(
                "orders.read", "Orders Read", null,
                enabled: false, required: false, emphasize: false, showInDiscoveryDocument: true);
            Assert.True(updated);
        });

        // Token request for disabled scope must fail immediately and discovery must drop it
        HttpResponseMessage tokenAfterDisable = await RequestClientCredentialsTokenAsync(http, "scope-client", InitialSecret, "orders.read");
        Assert.Equal(HttpStatusCode.BadRequest, tokenAfterDisable.StatusCode);
        Assert.DoesNotContain("orders.read", await GetDiscoveryScopesAsync(http));

        // Create a new API scope and verify immediate appearance in discovery
        await factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService scopeEditor = sp.GetRequiredService<IApiScopeEditorService>();
            AdminMutationResult created = await scopeEditor.CreateAsync("orders.write", "Orders Write", null);
            Assert.True(created.Succeeded);
        });
        Assert.Contains("orders.write", await GetDiscoveryScopesAsync(http));

        // Delete the API scope via ApiScopeListService and verify immediate removal
        await factory.RunInScopeAsync(async sp =>
        {
            IApiScopeListService scopeList = sp.GetRequiredService<IApiScopeListService>();
            ApiScopeDeleteResult deleted = await scopeList.DeleteApiScopeAsync("orders.write");
            Assert.Equal(ApiScopeDeleteResult.Deleted, deleted);
        });
        Assert.DoesNotContain("orders.write", await GetDiscoveryScopesAsync(http));

        // Create and delete a custom IdentityResource and verify immediate discovery updates
        await factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService idEditor = sp.GetRequiredService<IIdentityResourceEditorService>();
            AdminMutationResult created = await idEditor.CreateAsync(
                "custom_org", "Custom Org", null,
                enabled: true, required: false, emphasize: false, showInDiscoveryDocument: true,
                userClaims: ["org_id"]);
            Assert.True(created.Succeeded);
        });
        Assert.Contains("custom_org", await GetDiscoveryScopesAsync(http));

        await factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceListService idList = sp.GetRequiredService<IIdentityResourceListService>();
            IdentityResourceDeleteResult deleted = await idList.DeleteIdentityResourceAsync("custom_org");
            Assert.Equal(IdentityResourceDeleteResult.Deleted, deleted);
        });
        Assert.DoesNotContain("custom_org", await GetDiscoveryScopesAsync(http));
    }

    [Fact]
    public async Task CreatingClientAndApiResourceInAdmin_EvictsNegativeCacheAndUpdatesTokenAudiencesImmediately()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "seed-client", "spa-unused", "https://unused.example.test", "billing.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm negative client cache for a client that does not yet exist
        HttpResponseMessage missingBefore = await RequestClientCredentialsTokenAsync(http, "brand-new-m2m", "any", "billing.read");
        Assert.Equal(HttpStatusCode.BadRequest, missingBefore.StatusCode);

        // Warm resource cache before API resource exists
        _ = await GetDiscoveryScopesAsync(http);

        string generatedSecret = string.Empty;
        await factory.RunInScopeAsync(async sp =>
        {
            IClientCreateService createService = sp.GetRequiredService<IClientCreateService>();
            ClientCreateResult created = await createService.CreateClientAsync(new ClientCreateInputModel
            {
                ClientId = "brand-new-m2m",
                ClientName = "Brand New M2M",
                SelectedPreset = "m2m",
                RequireClientSecret = true,
                RequirePkce = false,
                GrantTypes = ["client_credentials"],
                AllowedScopes = ["billing.read"]
            });
            Assert.True(created.Success, created.ErrorMessage);
            generatedSecret = created.PlaintextSecret!;

            IApiResourceEditorService apiEditor = sp.GetRequiredService<IApiResourceEditorService>();
            SaveApiResourceBasicsResult apiCreated = await apiEditor.SaveBasicsAsync(new SaveApiResourceBasicsCommand(
                OriginalName: null,
                Name: ScopeName.Create("billing-api"),
                DisplayName: "Billing API",
                Description: null));
            Assert.True(apiCreated.Succeeded);

            AdminMutationResult attached = await apiEditor.AttachScopeAsync(
                ScopeName.Create("billing-api"),
                ScopeName.Create("billing.read"));
            Assert.True(attached.Succeeded);
        });

        // Newly created client succeeds immediately and token carries the new API resource audience
        HttpResponseMessage tokenResponse = await RequestClientCredentialsTokenAsync(http, "brand-new-m2m", generatedSecret, "billing.read");
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);

        using JsonDocument tokenDoc = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        string accessToken = tokenDoc.RootElement.GetProperty("access_token").GetString()!;
        JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
        Assert.Contains("billing-api", jwt.Audiences);
    }

    [Fact]
    public async Task FailedOrDeniedAdminMutation_DoesNotEvictValidCacheEntries()
    {
        using var factory = new AdminWebFactory();
        await SeedProtocolFixturesAsync(factory, "stable-client", "spa-unused", "https://unused.example.test", "api.read");

        using HttpClient http = factory.CreateClient();
        http.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        // Warm client cache
        HttpResponseMessage warmUp = await RequestClientCredentialsTokenAsync(http, "stable-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, warmUp.StatusCode);

        // Attempt a denied mutation (empty client name fails validation before commit)
        await factory.RunInScopeAsync(async sp =>
        {
            IClientOverviewService overview = sp.GetRequiredService<IClientOverviewService>();
            AdminMutationResult denied = await overview.UpdateClientBasicsAsync(ClientId.Create("stable-client"), "   ", null);
            Assert.False(denied.Succeeded);
        });

        // Cache must still be warm -> 0 ConfigurationDbContext SQL reads
        factory.ConfigurationCommands.Reset();
        HttpResponseMessage afterDenied = await RequestClientCredentialsTokenAsync(http, "stable-client", InitialSecret, "api.read");
        Assert.Equal(HttpStatusCode.OK, afterDenied.StatusCode);
        Assert.Equal(0, factory.ConfigurationCommands.ReadCount);
    }

    private static async Task SeedProtocolFixturesAsync(
        AdminWebFactory factory,
        string m2mClientId,
        string spaClientId,
        string corsOrigin,
        string apiScopeName)
    {
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();

            db.IdentityResources.Add(new Duende.IdentityServer.Models.IdentityResources.OpenId().ToEntity());

            db.ApiScopes.Add(new ApiScope(apiScopeName, apiScopeName)
            {
                Enabled = true,
                ShowInDiscoveryDocument = true
            }.ToEntity());

            db.Clients.Add(new Client
            {
                ClientId = m2mClientId,
                ClientName = m2mClientId,
                Enabled = true,
                RequireClientSecret = true,
                AllowedGrantTypes = GrantTypes.ClientCredentials,
                AllowedScopes = { apiScopeName },
                ClientSecrets = { new Secret(InitialSecret.Sha256()) }
            }.ToEntity());

            db.Clients.Add(new Client
            {
                ClientId = spaClientId,
                ClientName = spaClientId,
                Enabled = true,
                RequireClientSecret = false,
                RequirePkce = true,
                AllowedGrantTypes = GrantTypes.Code,
                RedirectUris = { $"{corsOrigin}/callback" },
                AllowedCorsOrigins = { corsOrigin },
                AllowedScopes = { "openid" }
            }.ToEntity());

            await db.SaveChangesAsync();
        });
    }

    private static Task<HttpResponseMessage> RequestClientCredentialsTokenAsync(
        HttpClient http,
        string clientId,
        string clientSecret,
        string scope)
    {
        var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["scope"] = scope
        });

        return http.PostAsync("/connect/token", content);
    }

    private static Task<HttpResponseMessage> SendCorsPreflightAsync(HttpClient http, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/.well-known/openid-configuration");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        return http.SendAsync(request);
    }

    private static async Task<List<string>> GetDiscoveryScopesAsync(HttpClient http)
    {
        HttpResponseMessage response = await http.GetAsync("/.well-known/openid-configuration");
        response.EnsureSuccessStatusCode();

        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement
            .GetProperty("scopes_supported")
            .EnumerateArray()
            .Select(e => e.GetString()!)
            .ToList();
    }
}
