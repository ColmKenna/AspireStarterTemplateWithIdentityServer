using Microsoft.Data.Sqlite;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminBootstrapTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_PreserveAdminRevocation_When_Restart(bool delete)
    {
        const string email = "admin@sales.local";
        string connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
        await using var anchor = new SqliteConnection(connectionString);
        await anchor.OpenAsync();

        await using (var first = new AdminWebFactory { DatabaseConnectionString = connectionString })
        {
            using var scope = first.Services.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            Assert.True((await roles.CreateAsync(new IdentityRole(Config.SysAdminRole))).Succeeded);
            var user = new ApplicationUser { UserName = email, Email = email, FullName = "Test Admin" };
            Assert.True((await users.CreateAsync(user, "Password123!")).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, Config.SysAdminRole)).Succeeded);
            var result = delete ? await users.DeleteAsync(user) : await users.RemoveFromRoleAsync(user, Config.SysAdminRole);
            Assert.True(result.Succeeded);
        }

        await using var second = new AdminWebFactory { DatabaseConnectionString = connectionString };
        using var verification = second.Services.CreateScope();
        var manager = verification.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = verification.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        Assert.True(await roleManager.RoleExistsAsync(Config.SysAdminRole));
        var reloaded = await manager.FindByEmailAsync(email);
        if (delete)
            Assert.Null(reloaded);
        else
        {
            Assert.NotNull(reloaded);
            Assert.False(await manager.IsInRoleAsync(reloaded, Config.SysAdminRole));
        }
    }
}
