using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Apis;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Apis;

/// <summary>
///     Exercises <see cref="ApiResourceEditorService" /> against a real (SQLite in-memory)
///     <see cref="ConfigurationDbContext" /> resolved from the shared <see cref="AdminWebFactory" /> DI container.
/// </summary>
public class ApiResourceEditorServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ApiResourceEditorServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedApiResourceAsync(ApiResource resource)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiResources.Add(resource);
            await configDb.SaveChangesAsync();
        });
    }

    // ---------- GetForEditAsync ----------

    [Fact]
    public async Task Should_ReturnPopulatedModel_When_GetForEditWithResourceExists()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        await SeedApiResourceAsync(new ApiResource
        {
            Name = name,
            DisplayName = "Display",
            Description = "Desc",
            Enabled = true
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));

            Assert.NotNull(editor);
            Assert.False(editor!.IsNew);
            Assert.Equal(name, editor.Name);
            Assert.Equal("Display", editor.DisplayName);
            Assert.True(editor.Enabled);
        });
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetForEditWithMissingResource()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            ApiResourceEditorModel? editor =
                await service.GetForEditAsync(ScopeName.Create(Guid.NewGuid().ToString("N")));

            Assert.Null(editor);
        });
    }

    // ---------- SaveBasicsAsync ----------

    [Fact]
    public async Task Should_CreateNewApiResource_When_SaveBasicsWithOriginalNameNull()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-new";

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result =
                await service.SaveBasicsAsync(new SaveApiResourceBasicsCommand(null, ScopeName.Create(name), "Display",
                    "Desc"));

            Assert.True(result.Succeeded);
            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(editor);
            Assert.True(editor!.Enabled);
        });
    }

    [Fact]
    public async Task Should_UpdateNameAndFields_When_SaveBasicsWithExistingResourceRenamed()
    {
        string tag = Guid.NewGuid().ToString("N");
        string originalName = $"{tag}-original";
        string newName = $"{tag}-renamed";
        await SeedApiResourceAsync(new ApiResource { Name = originalName, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result = await service.SaveBasicsAsync(
                new SaveApiResourceBasicsCommand(ScopeName.Create(originalName), ScopeName.Create(newName),
                    "New Display", "New Desc"));

            Assert.True(result.Succeeded);
            Assert.Null(await service.GetForEditAsync(ScopeName.Create(originalName)));
            ApiResourceEditorModel? renamed = await service.GetForEditAsync(ScopeName.Create(newName));
            Assert.NotNull(renamed);
            Assert.Equal("New Display", renamed!.DisplayName);
        });
    }

    [Fact]
    public async Task Should_UpdateFieldsWithoutCollision_When_SaveBasicsWithExistingResourceSameName()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-unchanged-name";
        await SeedApiResourceAsync(new ApiResource
        {
            Name = name,
            DisplayName = "Old Display",
            Description = "Old Desc",
            Enabled = true
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result = await service.SaveBasicsAsync(
                new SaveApiResourceBasicsCommand(ScopeName.Create(name), ScopeName.Create(name), "Updated Display",
                    "Updated Desc"));

            Assert.True(result.Succeeded);
            ApiResourceEditorModel? updated = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(updated);
            Assert.Equal("Updated Display", updated!.DisplayName);
            Assert.Equal("Updated Desc", updated.Description);
        });
    }

    [Fact]
    public async Task Should_ReturnConflict_When_SaveBasicsWithCreateCollision()
    {
        string tag = Guid.NewGuid().ToString("N");
        string existingName = $"{tag}-existing";
        await SeedApiResourceAsync(new ApiResource { Name = existingName, DisplayName = "Original", Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result = await service.SaveBasicsAsync(
                new SaveApiResourceBasicsCommand(null, ScopeName.Create(existingName), "Duplicate", "Desc"));

            Assert.Equal(AdminMutationStatus.Conflict, result.Status);
            Assert.True(result.Errors.ContainsKey("Basics.Name"));
            Assert.Contains(result.Errors["Basics.Name"],
                msg => msg.Contains($"An API resource named '{existingName}' already exists."));

            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(existingName));
            Assert.NotNull(editor);
            Assert.Equal("Original", editor!.DisplayName);
        });
    }

    [Fact]
    public async Task Should_ReturnNameCollision_When_SaveBasicsWithNameCollidesWithAnotherResource()
    {
        string tag = Guid.NewGuid().ToString("N");
        string existingName = $"{tag}-existing";
        string otherName = $"{tag}-other";
        await SeedApiResourceAsync(new ApiResource { Name = existingName, Enabled = true });
        await SeedApiResourceAsync(new ApiResource { Name = otherName, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result = await service.SaveBasicsAsync(
                new SaveApiResourceBasicsCommand(ScopeName.Create(otherName), ScopeName.Create(existingName), null,
                    null));

            Assert.Equal(AdminMutationStatus.Conflict, result.Status);
            Assert.True(result.Errors.ContainsKey("Basics.Name"));
            Assert.Contains(result.Errors["Basics.Name"],
                msg => msg.Contains($"An API resource named '{existingName}' already exists."));
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_SaveBasicsWithOriginalNameDoesNotExist()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            SaveApiResourceBasicsResult result = await service.SaveBasicsAsync(
                new SaveApiResourceBasicsCommand(ScopeName.Create(Guid.NewGuid().ToString("N")),
                    ScopeName.Create("irrelevant"), null, null));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    // ---------- Negative / idempotent branch coverage ----------

    [Fact]
    public async Task Should_ReturnNotFound_When_AttachScopeWithMissingResource()
    {
        string tag = Guid.NewGuid().ToString("N");
        string scopeName = $"{tag}-scope";
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(new ApiScope { Name = scopeName, Enabled = true });
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result =
                await service.AttachScopeAsync(ScopeName.Create($"{tag}-missing-api"), ScopeName.Create(scopeName));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_BeIdempotentAndReturnSuccess_When_AttachScopeWithScopeAlreadyAttached()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        string scopeName = $"{tag}-scope";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(new ApiScope { Name = scopeName, Enabled = true });
            await configDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult firstResult =
                await service.AttachScopeAsync(ScopeName.Create(name), ScopeName.Create(scopeName));
            Assert.True(firstResult.Succeeded);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result =
                await service.AttachScopeAsync(ScopeName.Create(name), ScopeName.Create(scopeName));

            Assert.True(result.Succeeded);
            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.Single(editor!.Scopes);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_CreateScopeWithMissingResource()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result = await service.CreateScopeAsync(
                new CreateApiResourceScopeCommand(ScopeName.Create($"{tag}-missing-api"), $"{tag}-scope", null));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_DetachScopeWithScopeNotAttached()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result =
                await service.DetachScopeAsync(ScopeName.Create(name), ScopeName.Create($"{tag}-never-attached"));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_AddClaimWithMissingResource()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result = await service.AddClaimAsync(
                new AddApiResourceClaimCommand(ScopeName.Create($"{tag}-missing-api"), ClaimType.Create("department")));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_BeIdempotent_When_AddClaimWithClaimAlreadyPresent()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult res1 =
                await service.AddClaimAsync(new AddApiResourceClaimCommand(ScopeName.Create(name),
                    ClaimType.Create("department")));
            AdminMutationResult res2 =
                await service.AddClaimAsync(new AddApiResourceClaimCommand(ScopeName.Create(name),
                    ClaimType.Create("department")));
            Assert.True(res1.Succeeded);
            Assert.True(res2.Succeeded);

            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.Single(editor!.Claims);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_RemoveClaimWithClaimDoesNotExist()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result =
                await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("never-added"));

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_SetEnabledWithMissingResource()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result = await service.SetEnabledAsync(ScopeName.Create($"{tag}-missing-api"), false);

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_RevokeSecretWithMissingResource()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            AdminMutationResult result = await service.RevokeSecretAsync(ScopeName.Create($"{tag}-missing-api"), 1);

            Assert.Equal(AdminMutationStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_PersistExpiration_When_AddSecretWithExpirationProvided()
    {
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-api";
        DateTime expiration = DateTime.UtcNow.AddDays(30);
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            ApiResourceAddSecretResult result =
                await service.AddSecretAsync(
                    new AddApiResourceSecretCommand(ScopeName.Create(name), "desc", expiration));
            Assert.True(result.Success);

            ApiResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            ApiResourceSecretItem secret = Assert.Single(editor!.Secrets);
            Assert.NotNull(secret.Expiration);
        });
    }

    [Fact]
    public async Task Should_CreateAndAttacheScopeThenDetachPreservesTheSystemScope_When_CreateScope()
    {
        string tag = Guid.NewGuid().ToString("N");
        string resourceName = $"{tag}-api";
        string scopeName = $"{tag}-scope";
        await SeedApiResourceAsync(new ApiResource { Name = resourceName, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult created = await service.CreateScopeAsync(
                new CreateApiResourceScopeCommand(ScopeName.Create(resourceName), scopeName, "Scope display"));

            Assert.True(created.Succeeded);
            Assert.Contains(scopeName, (await service.GetForEditAsync(ScopeName.Create(resourceName)))!.Scopes);
            Assert.Contains(scopeName, await service.GetAllApiScopeNamesAsync());

            AdminMutationResult detached =
                await service.DetachScopeAsync(ScopeName.Create(resourceName), ScopeName.Create(scopeName));

            Assert.True(detached.Succeeded);
            Assert.DoesNotContain(scopeName, (await service.GetForEditAsync(ScopeName.Create(resourceName)))!.Scopes);
            Assert.Contains(scopeName, await service.GetAllApiScopeNamesAsync());
        });
    }

    [Fact]
    public async Task Should_PersistBothSuccessfulMutations_When_SetEnabledThenDelete()
    {
        string name = $"{Guid.NewGuid():N}-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();

            Assert.True((await service.SetEnabledAsync(ScopeName.Create(name), false)).Succeeded);
            Assert.False((await service.GetForEditAsync(ScopeName.Create(name)))!.Enabled);

            Assert.True((await service.DeleteAsync(ScopeName.Create(name))).Succeeded);
            Assert.Null(await service.GetForEditAsync(ScopeName.Create(name)));
        });
    }

    [Fact]
    public async Task Should_RemoveTheSecretWithoutReturningItsValue_When_RevokeSecretWithExistingSecret()
    {
        string name = $"{Guid.NewGuid():N}-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceAddSecretResult added =
                await service.AddSecretAsync(new AddApiResourceSecretCommand(ScopeName.Create(name), "temporary",
                    null));
            ApiResourceSecretItem secret =
                Assert.Single((await service.GetForEditAsync(ScopeName.Create(name)))!.Secrets);

            Assert.True(added.Success);
            Assert.False(string.IsNullOrWhiteSpace(added.PlaintextSecret));
            Assert.True((await service.RevokeSecretAsync(ScopeName.Create(name), secret.Id)).Succeeded);
            Assert.Empty((await service.GetForEditAsync(ScopeName.Create(name)))!.Secrets);
        });
    }

    [Fact]
    public async Task Should_IssueFourReadCommands_When_LoadingResourceWithCollections()
    {
        string name = $"{Guid.NewGuid():N}-split-api";
        ApiResource resource = new()
        {
            Name = name,
            DisplayName = "Split Display",
            Enabled = true,
            Secrets = new List<ApiResourceSecret> { new() { Value = "s1" } },
            Scopes = new List<ApiResourceScope> { new() { Scope = "scope1" } },
            UserClaims = new List<ApiResourceClaim> { new() { Type = "claim1" } }
        };

        await SeedApiResourceAsync(resource);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));

            Assert.NotNull(model);
            Assert.Single(model!.Secrets);
            Assert.Single(model.Scopes);
            Assert.Single(model.Claims);
        });

        Assert.Equal(4, capture.ReadCount);
    }

    // ---------- Mutation query-scoping regression tests ----------

    private async Task<ApiResource> SeedPopulatedApiResourceAsync(string name)
    {
        ApiResource resource = new()
        {
            Name = name,
            DisplayName = "Populated API",
            Enabled = true,
            Secrets = new List<ApiResourceSecret>
            {
                new() { Value = "secret-1", Description = "Secret 1" },
                new() { Value = "secret-2", Description = "Secret 2" },
                new() { Value = "secret-3", Description = "Secret 3" }
            },
            Scopes = new List<ApiResourceScope>
            {
                new() { Scope = $"{name}.scope1" },
                new() { Scope = $"{name}.scope2" },
                new() { Scope = $"{name}.scope3" }
            },
            UserClaims = new List<ApiResourceClaim>
            {
                new() { Type = "claim1" },
                new() { Type = "claim2" },
                new() { Type = "claim3" }
            }
        };

        await SeedApiResourceAsync(resource);
        return resource;
    }

    private static string[] GetSelectCommands(ConfigurationDbCommandCounter capture) =>
        capture.Commands
            .Where(c => c.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            .ToArray();

    [Fact]
    public async Task Should_IssueSingleScalarResourceRead_When_AddSecretOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-add-secret-api";
        await SeedPopulatedApiResourceAsync(name);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceAddSecretResult result = await service.AddSecretAsync(
                new AddApiResourceSecretCommand(ScopeName.Create(name), "New secret", null));

            Assert.True(result.Success);
        });

        Assert.Equal(1, capture.ReadCount);
        string sql = Assert.Single(GetSelectCommands(capture));
        Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceScopes", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceClaims", sql, StringComparison.Ordinal);
        Assert.Equal([1], capture.SelectRowCounts);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(4, model!.Secrets.Count);
        });
    }

    [Fact]
    public async Task Should_IssueSingleFilteredSecretsRead_When_RevokeSecretOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-revoke-secret-api";
        ApiResource seeded = await SeedPopulatedApiResourceAsync(name);
        int targetSecretId = seeded.Secrets[1].Id;

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result = await service.RevokeSecretAsync(ScopeName.Create(name), targetSecretId);

            Assert.True(result.Succeeded);
        });

        Assert.Equal(1, capture.ReadCount);
        string sql = Assert.Single(GetSelectCommands(capture));
        Assert.Contains("ApiResourceSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceScopes", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceClaims", sql, StringComparison.Ordinal);
        Assert.Equal([1], capture.SelectRowCounts);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(2, model!.Secrets.Count);
            Assert.DoesNotContain(model.Secrets, s => s.Id == targetSecretId);
        });
    }

    [Fact]
    public async Task Should_IssueSingleFilteredScopesRead_When_AttachScopeOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-attach-scope-api";
        string newScope = $"{name}.scope4";
        await SeedPopulatedApiResourceAsync(name);
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(new ApiScope { Name = newScope, Enabled = true });
            await configDb.SaveChangesAsync();
        });

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result =
                await service.AttachScopeAsync(ScopeName.Create(name), ScopeName.Create(newScope));

            Assert.True(result.Succeeded);
        });

        // 1 resource + filtered scope lookup + 1 ApiScopes existence check
        Assert.Equal(2, capture.ReadCount);
        string[] selects = GetSelectCommands(capture);
        Assert.Equal(2, selects.Length);
        Assert.Contains("ApiResourceScopes", selects[0], StringComparison.Ordinal);
        Assert.All(selects, sql =>
        {
            Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ApiResourceClaims", sql, StringComparison.Ordinal);
        });
        Assert.Equal(1, capture.SelectRowCounts[0]);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(4, model!.Scopes.Count);
            Assert.Contains(newScope, model.Scopes);
        });
    }

    [Fact]
    public async Task Should_IssueSingleScalarResourceRead_When_CreateScopeOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-create-scope-api";
        string newScope = $"{name}.created";
        await SeedPopulatedApiResourceAsync(name);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result = await service.CreateScopeAsync(
                new CreateApiResourceScopeCommand(ScopeName.Create(name), newScope, "Created Scope"));

            Assert.True(result.Succeeded);
        });

        // 1 scalar resource lookup + 1 ApiScopes collision check + 1 IdentityResources collision check
        Assert.Equal(3, capture.ReadCount);
        string[] selects = GetSelectCommands(capture);
        Assert.Equal(3, selects.Length);
        Assert.All(selects, sql =>
        {
            Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ApiResourceScopes", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("ApiResourceClaims", sql, StringComparison.Ordinal);
        });
        Assert.Equal(1, capture.SelectRowCounts[0]);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(4, model!.Scopes.Count);
            Assert.Contains(newScope, model.Scopes);
        });
    }

    [Fact]
    public async Task Should_IssueSingleFilteredScopesRead_When_DetachScopeOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-detach-scope-api";
        string targetScope = $"{name}.scope2";
        await SeedPopulatedApiResourceAsync(name);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result =
                await service.DetachScopeAsync(ScopeName.Create(name), ScopeName.Create(targetScope));

            Assert.True(result.Succeeded);
        });

        Assert.Equal(1, capture.ReadCount);
        string sql = Assert.Single(GetSelectCommands(capture));
        Assert.Contains("ApiResourceScopes", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceClaims", sql, StringComparison.Ordinal);
        Assert.Equal([1], capture.SelectRowCounts);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(2, model!.Scopes.Count);
            Assert.DoesNotContain(targetScope, model.Scopes);
        });
    }

    [Fact]
    public async Task Should_IssueSingleFilteredClaimsRead_When_AddClaimOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-add-claim-api";
        await SeedPopulatedApiResourceAsync(name);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result = await service.AddClaimAsync(
                new AddApiResourceClaimCommand(ScopeName.Create(name), ClaimType.Create("claim4")));

            Assert.True(result.Succeeded);
        });

        Assert.Equal(1, capture.ReadCount);
        string sql = Assert.Single(GetSelectCommands(capture));
        Assert.Contains("ApiResourceClaims", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceScopes", sql, StringComparison.Ordinal);
        Assert.Equal([1], capture.SelectRowCounts);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(4, model!.Claims.Count);
            Assert.Contains("claim4", model.Claims);
        });
    }

    [Fact]
    public async Task Should_IssueSingleFilteredClaimsRead_When_RemoveClaimOnPopulatedResource()
    {
        string name = $"{Guid.NewGuid():N}-remove-claim-api";
        await SeedPopulatedApiResourceAsync(name);

        var capture = _factory.ConfigurationCommands.BeginCapture();

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result =
                await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("claim2"));

            Assert.True(result.Succeeded);
        });

        Assert.Equal(1, capture.ReadCount);
        string sql = Assert.Single(GetSelectCommands(capture));
        Assert.Contains("ApiResourceClaims", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceSecrets", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ApiResourceScopes", sql, StringComparison.Ordinal);
        Assert.Equal([1], capture.SelectRowCounts);

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            ApiResourceEditorModel? model = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(model);
            Assert.Equal(2, model!.Claims.Count);
            Assert.DoesNotContain("claim2", model.Claims);
        });
    }

    [Fact]
    public async Task Should_RecordErrorUnderCreateScopeScopeDisplayName_When_CreateScopeDisplayNameExceedsMaxLength()
    {
        string name = $"{Guid.NewGuid():N}-scope-display-api";
        await SeedApiResourceAsync(new ApiResource { Name = name, Enabled = true });

        await _factory.RunInScopeAsync(async sp =>
        {
            IApiResourceEditorService service = sp.GetRequiredService<IApiResourceEditorService>();
            AdminMutationResult result = await service.CreateScopeAsync(
                new CreateApiResourceScopeCommand(
                    ScopeName.Create(name),
                    $"{name}.read",
                    new string('d', ValidationConstants.MaxDisplayNameLength + 1)));

            Assert.Equal(AdminMutationStatus.ValidationFailed, result.Status);
            Assert.False(result.Errors.ContainsKey("CreateScope.DisplayName"));
            Assert.True(result.Errors.ContainsKey("CreateScope.ScopeDisplayName"));
        });
    }
}
