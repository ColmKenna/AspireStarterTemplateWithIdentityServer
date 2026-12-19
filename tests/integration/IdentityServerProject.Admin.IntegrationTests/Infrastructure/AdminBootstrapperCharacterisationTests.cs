using IdentityServerProject.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     Locks in what <see cref="AdminBootstrapper.BootstrapSysAdminAsync" /> does today, before it is
///     refactored. These tests describe current behaviour, not intended behaviour.
/// </summary>
public class AdminBootstrapperCharacterisationTests : IClassFixture<AdminWebFactory>
{
    private const string ValidPassword = "Password123!";

    private readonly AdminWebFactory _factory;

    public AdminBootstrapperCharacterisationTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WithBootstrapKeys_CreatesConfirmedSysAdmin()
    {
        string email = UniqueEmail("primary");

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", ValidPassword)));

        using IServiceScope scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser? user = await userManager.FindByEmailAsync(email);

        Assert.NotNull(user);
        Assert.Equal(email, user.UserName);
        Assert.True(user.EmailConfirmed);
        Assert.Equal("System Administrator", user.FullName);
        Assert.Equal(ApplicationUser.NormalizeFullName("System Administrator"), user.NormalizedFullName);
        Assert.True(await userManager.CheckPasswordAsync(user, ValidPassword));
        Assert.True(await userManager.IsInRoleAsync(user, Config.SysAdminRole));
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WithOnlyLegacySeedKeys_FallsBackToThem()
    {
        string email = UniqueEmail("legacy");

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("Seed:SysAdminEmail", email),
            ("Seed:SysAdminPassword", ValidPassword)));

        ApplicationUser? user = await FindUserAsync(email);
        Assert.NotNull(user);
    }

    [Theory]
    [InlineData(null, ValidPassword)]
    [InlineData("missing-password@sales.local", null)]
    [InlineData("   ", ValidPassword)]
    public async Task BootstrapSysAdminAsync_WithMissingCredentials_CreatesNothing(string? email, string? password)
    {
        // The legacy Seed:* keys are blanked so the AdminWebFactory environment cannot supply them.
        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", password),
            ("Seed:SysAdminEmail", null),
            ("Seed:SysAdminPassword", null)));

        if (!string.IsNullOrWhiteSpace(email))
            Assert.Null(await FindUserAsync(email));
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WhenUserExists_LeavesCredentialsAndRolesUnchanged()
    {
        string email = UniqueEmail("existing");
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var existing = new ApplicationUser { UserName = email, Email = email, FullName = "Existing User" };
            Assert.True((await userManager.CreateAsync(existing, "Existing123!")).Succeeded);
        }

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", ValidPassword)));

        using IServiceScope verifyScope = _factory.Services.CreateScope();
        var verifyManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser? user = await verifyManager.FindByEmailAsync(email);
        Assert.NotNull(user);
        Assert.Equal("Existing User", user.FullName);
        Assert.True(await verifyManager.CheckPasswordAsync(user, "Existing123!"));
        Assert.False(await verifyManager.IsInRoleAsync(user, Config.SysAdminRole));
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WithPasswordRejectedByIdentity_CreatesNoUser()
    {
        string email = UniqueEmail("weak");

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", "short")));

        Assert.Null(await FindUserAsync(email));
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WhenRoleIsMissing_CreatesIt()
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            IdentityRole? role = await roleManager.FindByNameAsync(Config.SysAdminRole);
            if (role is not null)
            {
                // Removing the role also removes memberships; other tests in this class create their
                // own users, so they do not depend on memberships that existed before this test.
                Assert.True((await roleManager.DeleteAsync(role)).Succeeded);
            }
        }

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", UniqueEmail("role")),
            ("AdminBootstrap:Password", ValidPassword)));

        using IServiceScope verifyScope = _factory.Services.CreateScope();
        var verifyRoles = verifyScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        Assert.True(await verifyRoles.RoleExistsAsync(Config.SysAdminRole));
    }

    [Fact]
    public async Task BootstrapSysAdminAsync_WhenRoleAssignmentFails_RemovesTheUserSoBootstrapCanBeRetried()
    {
        string email = UniqueEmail("role-failure");
        // A fresh base factory: AdminWebFactory.ConfigureWebHost replaces its SQLite connection, so
        // deriving from the shared fixture would swap the connection under the other tests.
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> failingFactory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddScoped<UserManager<ApplicationUser>, RoleAssignmentFailingUserManager>()));

        await AdminBootstrapper.BootstrapSysAdminAsync(failingFactory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", ValidPassword)));

        using IServiceScope scope = failingFactory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        Assert.IsType<RoleAssignmentFailingUserManager>(userManager);
        Assert.Null(await userManager.FindByEmailAsync(email));
    }

    private sealed class RoleAssignmentFailingUserManager(
        IUserStore<ApplicationUser> store,
        IOptions<IdentityOptions> optionsAccessor,
        IPasswordHasher<ApplicationUser> passwordHasher,
        IEnumerable<IUserValidator<ApplicationUser>> userValidators,
        IEnumerable<IPasswordValidator<ApplicationUser>> passwordValidators,
        ILookupNormalizer keyNormalizer,
        IdentityErrorDescriber errors,
        IServiceProvider services,
        ILogger<UserManager<ApplicationUser>> logger)
        : UserManager<ApplicationUser>(store, optionsAccessor, passwordHasher, userValidators, passwordValidators,
            keyNormalizer, errors, services, logger)
    {
        public override Task<IdentityResult> AddToRoleAsync(ApplicationUser user, string role) =>
            Task.FromResult(IdentityResult.Failed(new IdentityError { Description = "Role assignment failed." }));
    }

    private static string UniqueEmail(string tag) => $"bootstrap-{tag}-{Guid.NewGuid():N}@sales.local";

    private static IConfiguration Configuration(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private async Task<ApplicationUser?> FindUserAsync(string email)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await userManager.FindByEmailAsync(email);
    }
}
