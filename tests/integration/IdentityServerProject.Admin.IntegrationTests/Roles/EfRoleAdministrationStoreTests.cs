using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Services;
using IdentityServerProject.Services.Roles;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Roles;

public class EfRoleAdministrationStoreTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public Task Should_FilterAndPageByName_When_List() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        foreach (string name in new[] { "List-Zulu", "Other", "List-Alpha" })
            Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = name })).Status);

        var page = await store.GetRolesAsync(new ListQuery("list-", Pagination.From(2, 1)));
        Assert.Equal(2, page.TotalCount);
        Assert.Equal("List-Zulu", Assert.Single(page.Items).Name);
        var all = await store.GetRolesAsync(new ListQuery(null, Pagination.From(1, 100)));
        Assert.Contains(all.Items, item => item.Name == "Other");
    });

    [Fact]
    public Task Should_PersistChangesAndRejectDuplicates_When_CreateWithFindAndDelete() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var created = await store.CreateRoleAsync(new() { Name = "Auditor" });
        Assert.Equal(RoleCreateOutcome.Succeeded, created.Status);
        var id = created.RoleId ?? throw new InvalidOperationException("Missing role ID");
        Assert.Equal("Auditor", (await store.FindRoleAsync(id))!.Name);
        Assert.Equal(RoleCreateOutcome.NameCollision, (await store.CreateRoleAsync(new() { Name = "AUDITOR" })).Status);
        Assert.Equal(RoleDeleteOutcome.Succeeded, (await store.DeleteRoleAsync(id, "SysAdmin")).Status);
        Assert.Null(await store.FindRoleAsync(id));
        Assert.Equal(RoleDeleteOutcome.RoleNotFound, (await store.DeleteRoleAsync(id, "SysAdmin")).Status);
    });

    [Fact]
    public Task Should_ProtectAdministratorIgnoringCase_When_Delete() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var created = await store.CreateRoleAsync(new() { Name = "SysAdmin" });
        var id = created.RoleId ?? throw new InvalidOperationException("Missing role ID");
        Assert.Equal(RoleDeleteOutcome.ProtectedRoleBlocked, (await store.DeleteRoleAsync(id, "sysadmin")).Status);
        Assert.True((await store.FindRoleAsync(id))!.IsProtected);
    });

    [Fact]
    public Task Should_ReturnIdentityError_When_EmptyName() => factory.RunInScopeAsync(async sp =>
    {
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        var result = await store.CreateRoleAsync(new() { Name = "" });
        Assert.Equal(RoleCreateOutcome.ValidationFailed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Null(result.RoleId);
    });

    [Fact]
    public Task Should_MatchNormalizedPrefixIgnoringCaseAndExcludeMidString_When_List() => factory.RunInScopeAsync(async sp =>
    {
        string tag = Guid.NewGuid().ToString("N");
        var store = sp.GetRequiredService<IRoleAdministrationStore>();
        Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = $"{tag}-PrefixRole" })).Status);
        Assert.Equal(RoleCreateOutcome.Succeeded, (await store.CreateRoleAsync(new() { Name = $"Other-{tag}-MidRole" })).Status);

        ListResult<RoleListItem> result =
            await store.GetRolesAsync(new ListQuery($"  {tag.ToLowerInvariant()}-prefix  ", Pagination.From(1, 10)));

        RoleListItem item = Assert.Single(result.Items);
        Assert.Equal($"{tag}-PrefixRole", item.Name);

        ListResult<RoleListItem> midResult =
            await store.GetRolesAsync(new ListQuery("midrole", Pagination.From(1, 10)));
        Assert.DoesNotContain(midResult.Items, r => r.Name == $"Other-{tag}-MidRole");
    });

    [Fact]
    public Task Should_UseRoleNameIndexPrefixSeekWithoutLeadingWildcard_When_GetRolesWithFilter() => factory.RunInScopeAsync(async sp =>
    {
        ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
        await using var connection = SqlitePlanDatabase.Snapshot(db.Database.GetDbConnection());

        var capture = new ListQuerySqlCaptureInterceptor();
        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(capture)
            .Options;

        await using var interceptedDb = new ApplicationDbContext(options);
        var store = new EfRoleAdministrationStore(
            interceptedDb,
            sp.GetRequiredService<RoleManager<IdentityRole>>());

        await store.GetRolesAsync(new ListQuery("  role%_[]  ", Pagination.From(1, 20)));

        Assert.Equal(2, capture.Commands.Count);
        ListQuerySqlCaptureInterceptor.AssertAllLikePatternsArePrefixOnly(
            capture.Commands,
            expectedPattern: "ROLE[%][_][[][]]%");

        foreach ((string sql, IReadOnlyList<(string Name, object? Value)> parameters) in capture.Commands)
        {
            Assert.DoesNotContain("UPPER(", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("NormalizedName", sql, StringComparison.Ordinal);

            List<string> planLines =
                await ListQuerySqlCaptureInterceptor.ExplainQueryPlanWithLiteralLikeAsync(connection, sql, parameters);
            Assert.Contains(planLines, line => line.Contains("RoleNameIndex", StringComparison.Ordinal));
            Assert.DoesNotContain(planLines, line =>
                line.StartsWith("SCAN ", StringComparison.OrdinalIgnoreCase));
        }
    });
}
