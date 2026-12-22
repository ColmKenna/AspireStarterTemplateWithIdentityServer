using Moq;
using Microsoft.EntityFrameworkCore;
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
    public async Task Should_CreateConfirmedSysAdmin_When_BootstrapSysAdminWithBootstrapKeys()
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
    public async Task Should_FallBackToThem_When_BootstrapSysAdminWithOnlyLegacySeedKeys()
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
    [InlineData("missing-password@example.com", null)]
    [InlineData("   ", ValidPassword)]
    public async Task Should_CreateNothing_When_BootstrapSysAdminWithMissingCredentials(string? email, string? password)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        int usersBefore = await db.Users.CountAsync();

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", password)));

        Assert.Equal(usersBefore, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Should_LeaveCredentialsAndRolesUnchanged_When_BootstrapSysAdminWithUserExists()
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
    public async Task Should_CreateNoUser_When_BootstrapSysAdminWithPasswordRejectedByIdentity()
    {
        string email = UniqueEmail("weak");

        await AdminBootstrapper.BootstrapSysAdminAsync(_factory.Services, Configuration(
            ("AdminBootstrap:Email", email),
            ("AdminBootstrap:Password", "short")));

        Assert.Null(await FindUserAsync(email));
    }

    [Fact]
    public async Task Should_CreateIt_When_BootstrapSysAdminWithRoleIsMissing()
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
    public async Task Should_RemoveTheUserSoBootstrapCanBeRetried_When_BootstrapSysAdminWithRoleAssignmentFails()
    {
        string email = UniqueEmail("role-failure");
        using WebApplicationFactory<Program> failingFactory = _factory.WithWebHostBuilder(builder =>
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

    private static string UniqueEmail(string tag) => $"bootstrap-{tag}-{Guid.NewGuid():N}@example.com";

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_LogRoleCreationOrRollbackFailure_When_Bootstrap(bool roleCreationFails)
    {
        var roles = new Mock<RoleManager<IdentityRole>>(new Mock<IRoleStore<IdentityRole>>().Object,
            null!, null!, null!, null!);
        var users = new Mock<UserManager<ApplicationUser>>(new Mock<IUserStore<ApplicationUser>>().Object,
            null!, null!, null!, null!, null!, null!, null!, null!);
        var error = IdentityResult.Failed(new IdentityError { Description = "store failed" });
        roles.Setup(r => r.RoleExistsAsync(Config.SysAdminRole)).ReturnsAsync(!roleCreationFails);
        roles.Setup(r => r.CreateAsync(It.IsAny<IdentityRole>())).ReturnsAsync(error);
        users.Setup(m => m.CreateAsync(It.IsAny<ApplicationUser>(), ValidPassword)).ReturnsAsync(IdentityResult.Success);
        users.Setup(m => m.AddToRoleAsync(It.IsAny<ApplicationUser>(), Config.SysAdminRole)).ReturnsAsync(error);
        users.Setup(m => m.DeleteAsync(It.IsAny<ApplicationUser>())).ReturnsAsync(error);
        var log = new Mock<ILogger>();
        var loggerFactory = new Mock<ILoggerFactory>();
        loggerFactory.Setup(f => f.CreateLogger(It.IsAny<string>())).Returns(log.Object);
        await using var services = new ServiceCollection().AddSingleton(roles.Object).AddSingleton(users.Object)
            .AddSingleton(loggerFactory.Object).BuildServiceProvider();

        await AdminBootstrapper.BootstrapSysAdminAsync(services, Configuration(
            ("AdminBootstrap:Email", UniqueEmail("failed")), ("AdminBootstrap:Password", ValidPassword)));

        var calls = roleCreationFails ? Times.Never() : Times.Once();
        users.Verify(m => m.CreateAsync(It.IsAny<ApplicationUser>(), ValidPassword), calls);
        users.Verify(m => m.DeleteAsync(It.IsAny<ApplicationUser>()), calls);
        string expected = roleCreationFails ? "failed to create role" : "could not remove partially created user";
        Assert.Contains(log.Invocations, i => i.Method.Name == "Log" && Equals(i.Arguments[0], LogLevel.Error)
            && i.Arguments[2].ToString()!.Contains(expected, StringComparison.Ordinal));
    }
}
