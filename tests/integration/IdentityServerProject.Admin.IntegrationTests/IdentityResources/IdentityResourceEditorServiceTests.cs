using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.IdentityResources;
using IdentityServerProject.Services.Scopes;
using IdentityServerProject.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.IdentityResources;

/// <summary>
///     Exercises <see cref="IdentityResourceEditorService" /> against a real (SQLite in-memory) DI
///     container.
/// </summary>
/// <remarks>
///     The built-in resource under test is materialised from Duende's own
///     <c>IdentityResources.OpenId()</c> rather than a hand-built lookalike, because the defect this
///     suite guards against was precisely that the protection matched a claim literal instead of the
///     real resource. A fabricated row named "openid" would have passed the old code too.
/// </remarks>
public class IdentityResourceEditorServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public IdentityResourceEditorServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    /// <summary>
    ///     Seeds the genuine built-in openid resource if this shared connection does not have it yet.
    ///     Idempotent: every test here is a rejection test, so the row stays in its seeded state.
    /// </summary>
    private async Task EnsureBuiltInOpenIdResourceAsync()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            if (await configDb.IdentityResources.AnyAsync(r => r.Name == "openid")) return;

            IdentityResource entity = new Duende.IdentityServer.Models.IdentityResources.OpenId().ToEntity();
            entity.NonEditable = true;
            configDb.IdentityResources.Add(entity);
            await configDb.SaveChangesAsync();
        });
    }

    private async Task<string> CreateCustomResourceAsync(bool nonEditable, params string[] claims)
    {
        string name = $"custom-{Guid.NewGuid():N}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.IdentityResources.Add(new IdentityResource
            {
                Name = name,
                DisplayName = "Custom Resource",
                Enabled = true,
                NonEditable = nonEditable,
                UserClaims = claims.Select(c => new IdentityResourceClaim { Type = c }).ToList()
            });
            await configDb.SaveChangesAsync();
        });

        return name;
    }

    private async Task<IdentityResource> LoadAsync(string name)
    {
        IdentityResource? loaded = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            loaded = await configDb.IdentityResources
                .AsNoTracking()
                .Include(r => r.UserClaims)
                .FirstOrDefaultAsync(r => r.Name == name);
        });

        Assert.NotNull(loaded);
        return loaded!;
    }

    #region Missing resources are still reported as missing

    [Theory]
    [InlineData("basics")]
    [InlineData("add")]
    [InlineData("remove")]
    public async Task Should_ReportNotFoundRatherThanProtected_When_MutationsOnAMissingResource(string operation)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            string missing = $"missing-{Guid.NewGuid():N}";

            IdentityResourceEditResult result = operation switch
            {
                "basics" => await service.UpdateBasicsAsync(new UpdateIdentityResourceBasicsCommand(
                    ScopeName.Create(missing), "x", null, true, false, false, true)),
                "add" => await service.AddClaimAsync(ScopeName.Create(missing), ClaimType.Create("email")),
                _ => await service.RemoveClaimAsync(ScopeName.Create(missing), ClaimType.Create("email"))
            };

            Assert.Equal(IdentityResourceEditOutcome.NotFound, result.Outcome);
        });
    }

    #endregion

    [Fact]
    public async Task Should_PersistAllEditorFieldsAndClaims_When_CreateWithNewResource()
    {
        string name = $"{Guid.NewGuid():N}-resource";

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            AdminMutationResult result = await service.CreateAsync(new CreateIdentityResourceCommand(
                ScopeName.Create(name),
                "Resource display",
                "Resource description",
                false,
                true,
                true,
                false,
                new List<string> { "email", "name" }));

            Assert.True(result.Succeeded, result.ErrorMessage);
            IdentityResourceEditorModel? editor = await service.GetForEditAsync(ScopeName.Create(name));
            Assert.NotNull(editor);
            Assert.Equal("Resource display", editor!.DisplayName);
            Assert.Equal("Resource description", editor.Description);
            Assert.False(editor.Enabled);
            Assert.True(editor.Required);
            Assert.True(editor.Emphasize);
            Assert.False(editor.ShowInDiscoveryDocument);
            Assert.Equal(new[] { "email", "name" }, editor.UserClaims.OrderBy(claim => claim));
        });
    }

    [Fact]
    public async Task Should_PropagateTheDatabaseConstraintFailure_When_CreateWithDuplicateClaims()
    {
        string name = $"{Guid.NewGuid():N}-duplicate-claims";

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();

            await Assert.ThrowsAsync<DbUpdateException>(() => service.CreateAsync(new CreateIdentityResourceCommand(
                ScopeName.Create(name),
                "Resource display",
                null,
                true,
                false,
                false,
                true,
                new List<string> { "email", "email" })));
        });
    }

    [Fact]
    public async Task Should_ReturnFailureWithoutCreatingAResource_When_CreateWithNameUsedByAnApiScope()
    {
        string name = $"{Guid.NewGuid():N}-shared";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.ApiScopes.Add(new ApiScope { Name = name });
            await db.SaveChangesAsync();

            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            AdminMutationResult result = await service.CreateAsync(new CreateIdentityResourceCommand(
                ScopeName.Create(name), "Resource display", null, true, false, false, true, new List<string>()));

            Assert.False(result.Succeeded);
            Assert.Equal("An API scope with this name already exists.", result.ErrorMessage);
            Assert.False(await db.IdentityResources.AnyAsync(resource => resource.Name == name));
        });
    }

    #region The genuine built-in openid resource

    [Fact]
    public void Should_CarrySubAsARequiredResource_When_TheBuiltInOpenIdResource()
    {
        // Pins the two facts every other test in this region depends on. If Duende ever changed
        // either, the protection below would still pass while guarding the wrong thing.
        var model = new Duende.IdentityServer.Models.IdentityResources.OpenId();

        Assert.Equal("openid", model.Name);
        Assert.Contains("sub", model.UserClaims);
        Assert.True(model.Required);
    }

    [Fact]
    public async Task Should_RejectChangesWithoutMutation_When_UpdatingBuiltInOpenIdResource()
    {
        await EnsureBuiltInOpenIdResourceAsync();
        IdentityResource before = await LoadAsync("openid");

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();

            IdentityResourceEditResult result = await service.UpdateBasicsAsync(new UpdateIdentityResourceBasicsCommand(
                ScopeName.Create("openid"),
                "Hijacked",
                "Hijacked",
                false,
                false,
                false,
                false));

            Assert.Equal(IdentityResourceEditOutcome.Protected, result.Outcome);
            Assert.False(result.Success);
            Assert.NotNull(result.ErrorMessage);
        });

        IdentityResource after = await LoadAsync("openid");
        Assert.Equal(before.DisplayName, after.DisplayName);
        Assert.True(after.Enabled);
        Assert.True(after.ShowInDiscoveryDocument);
    }

    [Fact]
    public async Task Should_NotBeDisabled_When_UpdateBasicsWithBuiltInOpenIdResource()
    {
        // Called out separately from the test above because disabling is the single change that
        // breaks every client at once, and it is reachable from one checkbox in the editor.
        await EnsureBuiltInOpenIdResourceAsync();

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            IdentityResourceEditResult result = await service.UpdateBasicsAsync(new UpdateIdentityResourceBasicsCommand(
                ScopeName.Create("openid"), "OpenId", null, false, true, false, true));

            Assert.Equal(IdentityResourceEditOutcome.Protected, result.Outcome);
        });

        Assert.True((await LoadAsync("openid")).Enabled);
    }

    [Fact]
    public async Task Should_RejectClaimWithoutSaving_When_AddingClaimToBuiltInOpenIdResource()
    {
        // The hole the previous implementation left open: AddClaimAsync was the one mutation that
        // never consulted NonEditable, so a protected resource could be broadened and then never
        // narrowed again.
        await EnsureBuiltInOpenIdResourceAsync();

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            IdentityResourceEditResult result =
                await service.AddClaimAsync(ScopeName.Create("openid"), ClaimType.Create("email"));

            Assert.Equal(IdentityResourceEditOutcome.Protected, result.Outcome);
        });

        Assert.DoesNotContain((await LoadAsync("openid")).UserClaims, c => c.Type == "email");
    }

    [Fact]
    public async Task Should_RejectRemovalAndPreserveSub_When_RemovingSubFromBuiltInOpenIdResource()
    {
        await EnsureBuiltInOpenIdResourceAsync();

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            IdentityResourceEditResult result =
                await service.RemoveClaimAsync(ScopeName.Create("openid"), ClaimType.Create("sub"));

            Assert.Equal(IdentityResourceEditOutcome.Protected, result.Outcome);

            // The specific reason, not the generic one — the operator is told what sub is for.
            Assert.Contains("sub", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("required", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        });

        Assert.Contains((await LoadAsync("openid")).UserClaims, c => c.Type == "sub");
    }

    [Fact]
    public async Task Should_BeBlocked_When_DeleteIdentityResourceWithBuiltInOpenIdResource()
    {
        await EnsureBuiltInOpenIdResourceAsync();

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceListService service = sp.GetRequiredService<IIdentityResourceListService>();
            IdentityResourceDeleteResult result = await service.DeleteIdentityResourceAsync("openid");

            Assert.Equal(IdentityResourceDeleteResult.Blocked, result);
        });

        await LoadAsync("openid"); // asserts it still exists
    }

    #endregion

    #region NonEditable is honoured identically by all three mutations

    [Fact]
    public async Task Should_RejectANonEditableResourceIdentically_When_AllThreeMutations()
    {
        // The three methods drifted apart once already. Asserting them together, rather than in
        // three separate tests, is what makes a future divergence fail loudly.
        string name = await CreateCustomResourceAsync(true, "email");

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();

            IdentityResourceEditOutcome[] outcomes = new[]
            {
                (await service.UpdateBasicsAsync(new UpdateIdentityResourceBasicsCommand(
                    ScopeName.Create(name), "x", "x", true, false, false, true))).Outcome,
                (await service.AddClaimAsync(ScopeName.Create(name), ClaimType.Create("phone_number"))).Outcome,
                (await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("email"))).Outcome
            };

            Assert.All(outcomes, o => Assert.Equal(IdentityResourceEditOutcome.Protected, o));
        });

        IdentityResource after = await LoadAsync(name);
        Assert.Equal("Custom Resource", after.DisplayName);
        Assert.DoesNotContain(after.UserClaims, c => c.Type == "phone_number");
        Assert.Contains(after.UserClaims, c => c.Type == "email");
    }

    [Fact]
    public async Task Should_BeBlocked_When_DeleteIdentityResourceWithNonEditableResource()
    {
        string name = await CreateCustomResourceAsync(true);

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceListService service = sp.GetRequiredService<IIdentityResourceListService>();
            Assert.Equal(IdentityResourceDeleteResult.Blocked, await service.DeleteIdentityResourceAsync(name));
        });

        await LoadAsync(name);
    }

    #endregion

    #region Ordinary resources stay fully editable

    [Fact]
    public async Task Should_Succeed_When_UpdateBasicsWithOrdinaryResource()
    {
        string name = await CreateCustomResourceAsync(false);

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            IdentityResourceEditResult result = await service.UpdateBasicsAsync(new UpdateIdentityResourceBasicsCommand(
                ScopeName.Create(name), "Renamed", "New description", false, true, true, false));

            Assert.Equal(IdentityResourceEditOutcome.Success, result.Outcome);
            Assert.Null(result.ErrorMessage);
        });

        IdentityResource after = await LoadAsync(name);
        Assert.Equal("Renamed", after.DisplayName);
        Assert.False(after.Enabled);
        Assert.True(after.Emphasize);
    }

    [Fact]
    public async Task Should_Succeed_When_AddAndRemoveClaimWithOrdinaryResource()
    {
        string name = await CreateCustomResourceAsync(false, "email");

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            Assert.Equal(IdentityResourceEditOutcome.Success,
                (await service.AddClaimAsync(ScopeName.Create(name), ClaimType.Create("phone_number"))).Outcome);
            Assert.Equal(IdentityResourceEditOutcome.Success,
                (await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("email"))).Outcome);
        });

        IdentityResource after = await LoadAsync(name);
        Assert.Contains(after.UserClaims, c => c.Type == "phone_number");
        Assert.DoesNotContain(after.UserClaims, c => c.Type == "email");
    }

    [Fact]
    public async Task Should_Succeed_When_RemoveClaimWithSubFromAnOrdinaryResource()
    {
        // The sub invariant is scoped to the openid resource, not to the claim type globally.
        // A custom resource that happens to carry sub stays editable.
        string name = await CreateCustomResourceAsync(false, "sub", "email");

        await _factory.RunInScopeAsync(async sp =>
        {
            IIdentityResourceEditorService service = sp.GetRequiredService<IIdentityResourceEditorService>();
            Assert.Equal(IdentityResourceEditOutcome.Success,
                (await service.RemoveClaimAsync(ScopeName.Create(name), ClaimType.Create("sub"))).Outcome);
        });

        Assert.DoesNotContain((await LoadAsync(name)).UserClaims, c => c.Type == "sub");
    }

    #endregion

    [Theory]
    [InlineData("  ", "required")]
    [InlineData("bad name", "name")]
    [InlineData("openid", "openid")]
    public Task Should_ReturnErrorWithoutInserting_When_CreateInvalidOrReservedName(string name, string expected) =>
        _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IIdentityResourceEditorService>();
            var db = sp.GetRequiredService<ConfigurationDbContext>();
            int before = await db.IdentityResources.CountAsync();
            var result = await service.CreateAsync(new CreateIdentityResourceCommand(
                ScopeName.Create(name), null, null, true, false, false, true, []));
            Assert.False(result.Succeeded);
            Assert.Contains(expected, result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(before, await db.IdentityResources.CountAsync());
        });

    [Fact]
    public async Task Should_RejectCollision_When_CreateWithDuplicateName()
    {
        string name = await CreateCustomResourceAsync(false);
        await _factory.RunInScopeAsync(async sp =>
        {
            var service = sp.GetRequiredService<IIdentityResourceEditorService>();
            var result = await service.CreateAsync(new CreateIdentityResourceCommand(
                ScopeName.Create(name), null, null, true, false, false, true, []));
            Assert.False(result.Succeeded);
            Assert.Equal("An identity resource with this name already exists.", result.ErrorMessage);
        });
    }
}
