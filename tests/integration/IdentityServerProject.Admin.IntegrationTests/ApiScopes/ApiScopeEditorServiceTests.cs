using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.ApiScopes;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.ApiScopes;

/// <summary>
///     Exercises <see cref="ApiScopeEditorService" /> against a real (SQLite in-memory)
///     <see cref="ConfigurationDbContext" /> resolved from the shared <see cref="AdminWebFactory" /> DI container.
///     Every test seeds with a unique tag embedded in the scope name so assertions are
///     unaffected by data left behind by other tests sharing the same connection.
/// </summary>
public class ApiScopeEditorServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ApiScopeEditorServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedApiScopeAsync(ApiScope scope)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(scope);
            await configDb.SaveChangesAsync();
        });
    }

    // ---------- GetForEditAsync ----------

    [Fact]
    public async Task Should_ReturnPopulatedModelWithClaims_When_GetForEditWithScopeExists()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope
        {
            Name = name,
            DisplayName = "Display",
            Description = "Desc",
            UserClaims = new List<ApiScopeClaim> { new() { Type = "email" } }
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            ApiScopeEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));

            Assert.NotNull(editor);
            Assert.Equal(name, editor.Name);
            Assert.Equal("Display", editor.DisplayName);
            Assert.Equal("Desc", editor.Description);
            Assert.Equal(new[] { "email" }, editor.Claims);
        });
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetForEditWithMissingScope()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            ApiScopeEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(Guid.NewGuid().ToString("N")));

            Assert.Null(editor);
        });
    }

    // ---------- UpdateBasicsAsync ----------

    [Fact]
    public async Task Should_UpdateDisplayNameAndDescriptionButNotName_When_UpdateBasicsWithScopeExists()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope { Name = name, DisplayName = "Old", Description = "Old desc" });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.UpdateBasicsAsync(new UpdateApiScopeBasicsCommand(
                ScopeName.Create(name), "New", "New desc", false, true, true, false));

            Assert.True(success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope scope = await configDb.ApiScopes.SingleAsync(s => s.Name == name);

            Assert.Equal(name, scope.Name);
            Assert.Equal("New", scope.DisplayName);
            Assert.Equal("New desc", scope.Description);
            Assert.False(scope.Enabled);
            Assert.True(scope.Required);
            Assert.True(scope.Emphasize);
            Assert.False(scope.ShowInDiscoveryDocument);
        });
    }

    [Fact]
    public async Task Should_ReturnFalse_When_UpdateBasicsWithMissingScope()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.UpdateBasicsAsync(new UpdateApiScopeBasicsCommand(
                ScopeName.Create(Guid.NewGuid().ToString("N")), "New", "New desc", true, false, false, true));

            Assert.False(success);
        });
    }

    // ---------- AddClaimAsync ----------

    [Fact]
    public async Task Should_AddClaim_When_AddClaimWithNewClaimType()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope { Name = name });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.AddClaimAsync(ScopeName.Create(name), ClaimType.Create("email"));

            Assert.True(success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope scope = await configDb.ApiScopes.Include(s => s.UserClaims).SingleAsync(s => s.Name == name);

            Assert.Contains(scope.UserClaims, c => c.Type == "email");
        });
    }

    [Fact]
    public async Task Should_BeNoOp_When_AddClaimWithDuplicateClaimType()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope
            { Name = name, UserClaims = new List<ApiScopeClaim> { new() { Type = "email" } } });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.AddClaimAsync(ScopeName.Create(name), ClaimType.Create("email"));

            Assert.True(success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope scope = await configDb.ApiScopes.Include(s => s.UserClaims).SingleAsync(s => s.Name == name);

            Assert.Single(scope.UserClaims);
        });
    }

    [Fact]
    public async Task Should_ReturnFalse_When_AddClaimWithMissingScope()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.AddClaimAsync(ScopeName.Create(Guid.NewGuid().ToString("N")),
                ClaimType.Create("email"));

            Assert.False(success);
        });
    }

    // ---------- RemoveClaimAsync ----------

    [Fact]
    public async Task Should_RemoveClaim_When_RemoveClaimWithExistingClaimType()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope
            { Name = name, UserClaims = new List<ApiScopeClaim> { new() { Type = "email" } } });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("email"));

            Assert.True(success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope scope = await configDb.ApiScopes.Include(s => s.UserClaims).SingleAsync(s => s.Name == name);

            Assert.Empty(scope.UserClaims);
        });
    }

    [Fact]
    public async Task Should_ReturnFalse_When_RemoveClaimWithClaimTypeNotPresent()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(new ApiScope { Name = name });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("email"));

            Assert.False(success);
        });
    }

    [Fact]
    public async Task Should_ReturnFalse_When_RemoveClaimWithMissingScope()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();

            bool success = await service.RemoveClaimAsync(ScopeName.Create(Guid.NewGuid().ToString("N")),
                ClaimType.Create("email"));

            Assert.False(success);
        });
    }

    [Fact]
    public async Task Should_PersistTheSuppliedDisplayFieldsAndEnableIt_When_CreateWithNewScope()
    {
        string name = $"{Guid.NewGuid():N}-scope";

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();
            AdminMutationResult result = await service.CreateAsync(new CreateApiScopeCommand(
                ScopeName.Create(name), "Scope display", "Scope description"));

            Assert.True(result.Succeeded, result.ErrorMessage);
            ApiScopeEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(editor);
            Assert.Equal("Scope display", editor!.DisplayName);
            Assert.Equal("Scope description", editor.Description);
            Assert.True(editor.Enabled);
        });
    }

    [Fact]
    public async Task Should_ReturnFailureWithoutCreatingAScope_When_CreateWithNameUsedByAnIdentityResource()
    {
        string name = $"{Guid.NewGuid():N}-shared";
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.IdentityResources.Add(new IdentityResource { Name = name });
            await db.SaveChangesAsync();

            IApiScopeEditorService service = sp.GetRequiredService<IApiScopeEditorService>();
            AdminMutationResult result = await service.CreateAsync(new CreateApiScopeCommand(
                ScopeName.Create(name), "Scope display", null));

            Assert.False(result.Succeeded);
            Assert.Equal("An identity resource with this name already exists.", result.ErrorMessage);
            Assert.False(await db.ApiScopes.AnyAsync(scope => scope.Name == name));
        });
    }
}