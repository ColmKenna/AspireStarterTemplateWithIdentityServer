using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace IdentityServerProject.Data;

public static class AdminBootstrapper
{
    public static async Task BootstrapSysAdminAsync(IServiceProvider services, IConfiguration configuration)
    {
        using IServiceScope scope = services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(nameof(AdminBootstrapper));

        if (!TryReadCredentials(configuration, out string email, out string password))
        {
            logger.LogError("Admin bootstrap aborted: 'AdminBootstrap:Email' and 'AdminBootstrap:Password' must be configured.");
            return;
        }

        if (!await EnsureRoleExistsAsync(roleManager, logger))
            return;

        ApplicationUser? user = await CreateSysAdminUserAsync(userManager, email, password, logger);
        if (user is null)
            return;

        if (await AssignRoleOrRollbackAsync(userManager, user, email, logger))
            logger.LogInformation("Administrator account '{Email}' successfully created via one-time bootstrap.", email);
    }

    private static bool TryReadCredentials(IConfiguration configuration, out string email, out string password)
    {
        string? configuredEmail = configuration["AdminBootstrap:Email"] ?? configuration["Seed:SysAdminEmail"];
        string? configuredPassword = configuration["AdminBootstrap:Password"] ?? configuration["Seed:SysAdminPassword"];

        if (string.IsNullOrWhiteSpace(configuredEmail) || string.IsNullOrWhiteSpace(configuredPassword))
        {
            email = string.Empty;
            password = string.Empty;
            return false;
        }

        email = configuredEmail;
        password = configuredPassword;
        return true;
    }

    private static async Task<bool> EnsureRoleExistsAsync(RoleManager<IdentityRole> roleManager, ILogger logger)
    {
        if (await roleManager.RoleExistsAsync(Config.SysAdminRole))
            return true;

        IdentityResult roleResult = await roleManager.CreateAsync(new IdentityRole(Config.SysAdminRole));
        if (roleResult.Succeeded)
            return true;

        logger.LogError("Admin bootstrap failed to create role '{Role}': {Errors}",
            Config.SysAdminRole, FormatIdentityErrors(roleResult));
        return false;
    }

    private static async Task<ApplicationUser?> CreateSysAdminUserAsync(
        UserManager<ApplicationUser> userManager,
        string email,
        string password,
        ILogger logger)
    {
        if (await userManager.FindByEmailAsync(email) is not null)
        {
            logger.LogWarning("Admin bootstrap skipped: User '{Email}' already exists. Refusing to alter existing credentials or roles.", email);
            return null;
        }

        const string fullName = "System Administrator";
        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = fullName,
            NormalizedFullName = ApplicationUser.NormalizeFullName(fullName)
        };

        IdentityResult result = await userManager.CreateAsync(user, password);
        if (!result.Succeeded)
        {
            logger.LogError("Admin bootstrap failed to create user: {Errors}", FormatIdentityErrors(result));
            return null;
        }

        return user;
    }

    private static async Task<bool> AssignRoleOrRollbackAsync(
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        string email,
        ILogger logger)
    {
        IdentityResult roleAssignment = await userManager.AddToRoleAsync(user, Config.SysAdminRole);
        if (roleAssignment.Succeeded)
            return true;

        logger.LogError("Admin bootstrap failed to add user '{Email}' to role '{Role}': {Errors}",
            email, Config.SysAdminRole, FormatIdentityErrors(roleAssignment));

        // A user without the role would trip the "already exists" guard above on every later
        // run, so remove it and leave the bootstrap repeatable once the cause is fixed.
        IdentityResult cleanup = await userManager.DeleteAsync(user);
        if (!cleanup.Succeeded)
            logger.LogError(
                "Admin bootstrap could not remove partially created user '{Email}'; delete it manually before retrying: {Errors}",
                email, FormatIdentityErrors(cleanup));
        return false;
    }

    private static string FormatIdentityErrors(IdentityResult result) =>
        string.Join(", ", result.Errors.Select(e => e.Description));
}

