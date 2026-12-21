using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.Models;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PersistedGrant = Duende.IdentityServer.EntityFramework.Entities.PersistedGrant;
using UserClaim = IdentityServerProject.Services.Users.UserClaim;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

/// <summary>
///     Exercises <see cref="UserDetailsService" /> against a real (SQLite in-memory) DI container.
///     Every test uses a unique tag for role/user names so assertions are unaffected by data left
///     behind by other tests sharing the same connection (AdminWebFactory is a class fixture).
/// </summary>
public class UserDetailsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public UserDetailsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static async Task<ApplicationUser> CreateUserAsync(UserManager<ApplicationUser> userManager, string tag,
        string suffix)
    {
        var user = new ApplicationUser
        {
            UserName = $"{tag}-user-{suffix}",
            Email = $"{tag}-{suffix}@sales.local",
            FullName = $"{tag} User {suffix}"
        };
        IdentityResult result = await userManager.CreateAsync(user, "Password123!");
        Assert.True(result.Succeeded);
        return user;
    }

    [Fact]
    public async Task Should_ReturnNull_When_GetUserDetailsWithNonExistentUser()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDetailsModel? result =
                await service.GetUserDetailsAsync(
                    new UserActionContext(UserId.Create("non-existent-user-id-xyz"), null));
            Assert.Null(result);
        });
    }

    [Fact]
    public async Task Should_ReturnRolesClaimsAndSelfFlag_When_GetUserDetailsWithExistingUser()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            string roleName = $"{tag}-role";
            await roleManager.CreateAsync(new IdentityRole(roleName));

            ApplicationUser user = await CreateUserAsync(userManager, tag, "alpha");
            await userManager.AddToRoleAsync(user, roleName);
            await userManager.AddClaimAsync(user, new Claim("dept", "Engineering"));

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            UserDetailsModel? result =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create(user.Id)));
            Assert.NotNull(result);
            Assert.Contains(roleName, result!.AssignedRoles);
            Assert.Contains(roleName, result.AllRoles);
            Assert.Contains(result.Claims, c => c.Type == "dept" && c.Value == "Engineering");
            Assert.True(result.IsCurrentUser);

            UserDetailsModel? resultAsOther =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create("someone-else-id")));
            Assert.False(resultAsOther!.IsCurrentUser);
        });
    }

    [Fact]
    public async Task Should_AssignRole_When_AddRoleWithExistingRole()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            string roleName = $"{tag}-role";
            await roleManager.CreateAsync(new IdentityRole(roleName));
            ApplicationUser user = await CreateUserAsync(userManager, tag, "addrole");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            RoleChangeResult result = await service.AddRoleAsync(UserId.Create(user.Id), roleName);

            Assert.True(result.Success);
            Assert.True(await userManager.IsInRoleAsync(user, roleName));
        });
    }

    [Fact]
    public async Task Should_Succeed_When_RemoveRoleWithNotSoleHolder()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            string roleName = $"{tag}-role";
            await roleManager.CreateAsync(new IdentityRole(roleName));

            ApplicationUser userA = await CreateUserAsync(userManager, tag, "a");
            ApplicationUser userB = await CreateUserAsync(userManager, tag, "b");
            await userManager.AddToRoleAsync(userA, roleName);
            await userManager.AddToRoleAsync(userB, roleName);

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            RoleChangeResult result = await service.RemoveRoleAsync(UserId.Create(userA.Id), roleName);

            Assert.True(result.Success);
            Assert.False(await userManager.IsInRoleAsync(userA, roleName));
            Assert.True(await userManager.IsInRoleAsync(userB, roleName));
        });
    }

    [Fact]
    public async Task Should_Succeed_When_RemoveRoleWithSoleHolderOfOrdinaryRole()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            string roleName = $"{tag}-role";
            await roleManager.CreateAsync(new IdentityRole(roleName));

            ApplicationUser soleHolder = await CreateUserAsync(userManager, tag, "sole");
            await userManager.AddToRoleAsync(soleHolder, roleName);

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            RoleChangeResult result = await service.RemoveRoleAsync(UserId.Create(soleHolder.Id), roleName);

            Assert.True(result.Success);
            Assert.False(await userManager.IsInRoleAsync(soleHolder, roleName));
        });
    }

    [Fact]
    public async Task Should_RoundTripClaim_When_AddingThenRemovingClaim()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "claims");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            ClaimChangeResult addResult =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim("dept", "Sales"));
            Assert.True(addResult.Success);

            UserDetailsModel? afterAdd =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(user.Id), null));
            Assert.Contains(afterAdd!.Claims, c => c.Type == "dept" && c.Value == "Sales");

            ClaimChangeResult removeResult =
                await service.RemoveClaimAsync(UserId.Create(user.Id), new UserClaim("dept", "Sales"));
            Assert.True(removeResult.Success);

            UserDetailsModel? afterRemove =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(user.Id), null));
            Assert.DoesNotContain(afterRemove!.Claims, c => c.Type == "dept" && c.Value == "Sales");
        });
    }

    [Theory]
    // Short OIDC/JWT forms and the WS-* URI forms Identity authorization reads by default, plus
    // the casing and whitespace variants that ClaimsIdentity would still honour.
    [InlineData("role")]
    [InlineData("roles")]
    [InlineData("ROLE")]
    [InlineData(" role ")]
    [InlineData("sub")]
    [InlineData("amr")]
    [InlineData("idp")]
    [InlineData("http://schemas.microsoft.com/ws/2008/06/identity/claims/role")]
    [InlineData("http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier")]
    [InlineData("AspNet.Identity.SecurityStamp")]
    public async Task Should_RejectClaimWithoutStoring_When_AddingReservedClaimType(string claimType)
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reserved");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ClaimChangeResult result =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim(claimType, Config.SysAdminRole));

            Assert.False(result.Success);
            Assert.Contains("reserved", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await userManager.GetClaimsAsync(user));
        });
    }

    [Fact]
    public void Should_BeTheShortFormBecauseAddAspNetIdentityOverridesIt_When_ConfiguredRoleClaimType()
    {
        // Duende's AddAspNetIdentity<TUser>() rewrites IdentityOptions.ClaimsIdentity to the JWT
        // short forms, so the type that actually satisfies RequireRole here is "role" - NOT
        // ClaimTypes.Role, which is what an untested deny-list would most likely have blocked.
        // The deny-list covers both, and derives the live value from options rather than assuming.
        IdentityOptions identityOptions = _factory.Services.GetRequiredService<IOptions<IdentityOptions>>().Value;

        Assert.Equal("role", identityOptions.ClaimsIdentity.RoleClaimType);
        Assert.Equal("sub", identityOptions.ClaimsIdentity.UserIdClaimType);
    }

    [Fact]
    public async Task Should_NotGrantSysAdminOnThePrincipal_When_AddClaimWithRoleClaim()
    {
        // The reason the guard exists: UserClaimsPrincipalFactory copies stored user claims onto
        // the principal verbatim, so a role-typed user claim satisfies RequireRole(SysAdmin)
        // without any AspNetUserRoles row - invisible to the Roles tab, to GetUsersInRoleAsync,
        // and to the Last-Admin Guard that counts role holders.
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            string roleClaimType =
                sp.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.RoleClaimType;
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "escalate");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ClaimChangeResult result = await service.AddClaimAsync(UserId.Create(user.Id),
                new UserClaim(roleClaimType, Config.SysAdminRole));

            Assert.False(result.Success);

            IUserClaimsPrincipalFactory<ApplicationUser> principalFactory =
                sp.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            ClaimsPrincipal principal = await principalFactory.CreateAsync(user);

            Assert.False(principal.IsInRole(Config.SysAdminRole));
            Assert.DoesNotContain(await userManager.GetRolesAsync(user), r => r == Config.SysAdminRole);
        });
    }

    [Fact]
    public async Task Should_GrantSysAdmin_When_RoleClaimWrittenOutsideTheEditor()
    {
        // Characterises the framework behaviour the guard defends against, using the role claim
        // type this deployment is actually configured with. If this ever stops holding, the
        // deny-list is protecting against something that no longer exists and should be revisited
        // - it is not asserting desirable behaviour.
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            string roleClaimType =
                sp.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.RoleClaimType;
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "characterise");

            await userManager.AddClaimAsync(user, new Claim(roleClaimType, Config.SysAdminRole));

            IUserClaimsPrincipalFactory<ApplicationUser> principalFactory =
                sp.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            ClaimsPrincipal principal = await principalFactory.CreateAsync(user);

            Assert.True(principal.IsInRole(Config.SysAdminRole));

            // ...and it is invisible everywhere a role grant is meant to be visible.
            Assert.Empty(await userManager.GetRolesAsync(user));
            Assert.DoesNotContain(await userManager.GetUsersInRoleAsync(Config.SysAdminRole), u => u.Id == user.Id);
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_BeRejectedWithoutThrowing_When_AddClaimWithBlankClaimType(string claimType)
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "blank");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ClaimChangeResult result =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim(claimType, "anything"));

            Assert.False(result.Success);
            Assert.Contains("required", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await userManager.GetClaimsAsync(user));
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Should_BeRejectedWithoutMutation_When_AddClaimWithBlankClaimValue(string claimValue)
    {
        string tag = Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "blank-value");
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            ClaimChangeResult result =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim("dept", claimValue));

            Assert.False(result.Success);
            Assert.Contains("required", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await userManager.GetClaimsAsync(user));
        });
    }

    [Fact]
    public async Task Should_BeAccepted_When_AddClaimWithMaximumLengths()
    {
        string tag = Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "max-claim");
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            string type = new('t', ValidationConstants.MaxClaimTypeLength);
            string value = new('v', ValidationConstants.MaxClaimValueLength);

            ClaimChangeResult result = await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim(type, value));

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains(await userManager.GetClaimsAsync(user),
                claim => claim.Type == type && claim.Value == value);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_BeRejected_When_AddClaimWithOverMaximumLength(bool overlongType)
    {
        string tag = Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "long-claim");
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            string type = overlongType ? new string('t', ValidationConstants.MaxClaimTypeLength + 1) : "dept";
            string value = overlongType ? "Sales" : new string('v', ValidationConstants.MaxClaimValueLength + 1);

            ClaimChangeResult result = await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim(type, value));

            Assert.False(result.Success);
            Assert.Contains("cannot exceed", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await userManager.GetClaimsAsync(user));
        });
    }

    [Fact]
    public async Task Should_BeRejectedAndStoredOnce_When_AddClaimWithExactDuplicate()
    {
        string tag = Guid.NewGuid().ToString("N");
        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "duplicate-claim");
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            Assert.True((await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim("dept", "Sales"))).Success);
            ClaimChangeResult duplicate =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim("dept", "Sales"));

            Assert.False(duplicate.Success);
            Assert.Contains("already", duplicate.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Single(await userManager.GetClaimsAsync(user),
                claim => claim.Type == "dept" && claim.Value == "Sales");
        });
    }

    [Theory]
    // Ordinary profile and application claims must keep working against the *real* container
    // config, not just IdentityOptions defaults. "name" matters most: Duende sets
    // UserNameClaimType to it and SeedData writes it onto every user, so a deny-list derived
    // naively from IdentityOptions would break seeding and every existing account.
    [InlineData("name")]
    [InlineData("email")]
    [InlineData("dept")]
    [InlineData("given_name")]
    public async Task Should_BeAcceptedUnderTheRealConfiguration_When_AddClaimWithOrdinaryClaimType(string claimType)
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, $"ordinary-{claimType}");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ClaimChangeResult result =
                await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim(claimType, "some-value"));

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Contains(await userManager.GetClaimsAsync(user),
                c => c.Type == claimType && c.Value == "some-value");
        });
    }

    [Fact]
    public async Task Should_TrimTheClaimTypeBeforeStoring_When_AddClaim()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "trim");

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            Assert.True((await service.AddClaimAsync(UserId.Create(user.Id), new UserClaim("  dept  ", "Sales")))
                .Success);

            IList<Claim> claims = await userManager.GetClaimsAsync(user);
            Assert.Contains(claims, c => c.Type == "dept");
        });
    }

    [Fact]
    public async Task Should_StillAllowRemoval_When_RemovingReservedClaim()
    {
        // Removal only ever de-escalates, and reserved claims written before the guard existed
        // need a cleanup path through the same UI that surfaces them.
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "cleanup");
            await userManager.AddClaimAsync(user, new Claim(ClaimTypes.Role, Config.SysAdminRole));

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ClaimChangeResult result = await service.RemoveClaimAsync(UserId.Create(user.Id),
                new UserClaim(ClaimTypes.Role, Config.SysAdminRole));

            Assert.True(result.Success);
            Assert.Empty(await userManager.GetClaimsAsync(user));
        });
    }

    [Fact]
    public async Task Should_FlagReservedClaimsForRemediation_When_GetUserDetails()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "flagged");
            await userManager.AddClaimAsync(user, new Claim(ClaimTypes.Role, Config.SysAdminRole));
            await userManager.AddClaimAsync(user, new Claim("dept", "Engineering"));

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDetailsModel? result =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(user.Id), null));

            Assert.True(result!.Claims.Single(c => c.Type == ClaimTypes.Role).IsReserved);
            Assert.False(result.Claims.Single(c => c.Type == "dept").IsReserved);
        });
    }

    [Fact]
    public async Task Should_RevokeGrantsAndReturnCount_When_RevokeUserAccessWithOtherUser()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "sessions");

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-grant-1",
                Type = "user_consent",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(1),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserAccessRevokeResult result =
                await service.RevokeUserAccessAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create("some-other-admin-id")));

            Assert.True(result.Success);
            Assert.Equal(1, result.RevokedGrantCount);
            Assert.Empty(grantDb.PersistedGrants.Where(g => g.SubjectId == user.Id));
        });
    }

    [Fact]
    public async Task Should_BeBlockedByViewingSelfGuard_When_RevokeUserAccessWithSelf()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "self");

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-self-grant",
                Type = "user_consent",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(1),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserAccessRevokeResult result =
                await service.RevokeUserAccessAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create(user.Id)));

            Assert.False(result.Success);
            Assert.Contains("own", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
            Assert.Single(grantDb.PersistedGrants.Where(g => g.SubjectId == user.Id));
        });
    }

    [Fact]
    public async Task Should_UnlockSuccessfully_When_UnlockUserWithLockedUser()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "locked");
            await userManager.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(2));

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(user.Id));

            Assert.Equal(UserUnlockStatus.Succeeded, result.Status);

            ApplicationUser? refreshedUser = await userManager.FindByIdAsync(user.Id);
            Assert.False(refreshedUser!.LockoutEnd.HasValue && refreshedUser.LockoutEnd.Value > DateTimeOffset.UtcNow);
        });
    }

    [Fact]
    public async Task Should_ReturnNotFound_When_UnlockUserWithNonExistentUser()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create("non-existent-user-id"));

            Assert.Equal(UserUnlockStatus.NotFound, result.Status);
        });
    }

    [Fact]
    public async Task Should_ReplaceTheExistingPassword_When_ResetPasswordWithValidPassword()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reset-password");
            userId = user.Id;
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            PasswordResetResult result = await service.ResetPasswordAsync(UserId.Create(user.Id), "NewPassword123!");

            Assert.True(result.Success, result.ErrorMessage);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser? user = await userManager.FindByIdAsync(userId);

            Assert.NotNull(user);
            Assert.False(await userManager.CheckPasswordAsync(user!, "Password123!"));
            Assert.True(await userManager.CheckPasswordAsync(user, "NewPassword123!"));
        });
    }

    [Fact]
    public async Task Should_BeRejectedWithoutChangingTheExistingPassword_When_ResetPasswordWithBlankPassword()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "blank-password");
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            PasswordResetResult result = await service.ResetPasswordAsync(UserId.Create(user.Id), "   ");

            Assert.False(result.Success);
            Assert.Equal("Password is required.", result.ErrorMessage);
            Assert.True(await userManager.CheckPasswordAsync(user, "Password123!"));
        });
    }

    [Fact]
    public async Task Should_RevokePersistedGrantsAndSendBackChannelLogout_When_ResetPasswordWithValidPassword()
    {
        string tag = Guid.NewGuid().ToString("N");
        string targetUserId = string.Empty;
        string otherUserId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser targetUser = await CreateUserAsync(userManager, tag, "reset-grants-target");
            ApplicationUser otherUser = await CreateUserAsync(userManager, tag, "reset-grants-other");
            targetUserId = targetUser.Id;
            otherUserId = otherUser.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.AddRange(
                new PersistedGrant
                {
                    Key = $"{tag}-target-refresh-1",
                    Type = "refresh_token",
                    ClientId = $"{tag}-web-client",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(30),
                    Data = "{}"
                },
                new PersistedGrant
                {
                    Key = $"{tag}-target-refresh-2",
                    Type = "refresh_token",
                    ClientId = $"{tag}-mobile-client",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(90),
                    Data = "{}"
                },
                new PersistedGrant
                {
                    Key = $"{tag}-target-reference-3",
                    Type = "reference_token",
                    ClientId = $"{tag}-web-client",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddHours(1),
                    Data = "{}"
                },
                new PersistedGrant
                {
                    Key = $"{tag}-other-refresh-1",
                    Type = "refresh_token",
                    ClientId = $"{tag}-web-client",
                    SubjectId = otherUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(30),
                    Data = "{}"
                });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            PasswordResetResult result =
                await service.ResetPasswordAsync(UserId.Create(targetUser.Id), "NewPassword123!");

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Null(result.WarningMessage);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            Assert.Empty(grantDb.PersistedGrants.Where(g => g.SubjectId == targetUserId));
            Assert.Single(grantDb.PersistedGrants.Where(g => g.SubjectId == otherUserId));
        });

        LogoutNotificationContext notification = Assert.Single(
            _factory.BackChannelLogout.Calls, c => c.SubjectId == targetUserId);
        Assert.Equal(
            [$"{tag}-mobile-client", $"{tag}-web-client"],
            notification.ClientIds.OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Should_LeavePersistedGrantsUntouchedAndSkipBackChannelLogout_When_ResetPasswordWithValidationFailed()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reset-invalid-pw");
            userId = user.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-keep-grant",
                Type = "refresh_token",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(30),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();

            PasswordResetResult blankResult = await service.ResetPasswordAsync(UserId.Create(user.Id), "   ");
            Assert.False(blankResult.Success);

            PasswordResetResult weakResult = await service.ResetPasswordAsync(UserId.Create(user.Id), "short");
            Assert.False(weakResult.Success);

            Assert.Single(grantDb.PersistedGrants.Where(g => g.SubjectId == user.Id));
        });

        Assert.DoesNotContain(_factory.BackChannelLogout.Calls, c => c.SubjectId == userId);
    }

    [Fact]
    public async Task Should_PreservePasswordResetAndGrantDeletionAndAuditFailure_When_ResetPasswordWithBackChannelLogoutThrows()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reset-logout-throws");
            userId = user.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-throws-grant",
                Type = "refresh_token",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(30),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();
        });

        _factory.BackChannelLogout.OnSendAsync = (ctx, _) =>
        {
            if (ctx.SubjectId == userId)
                throw new InvalidOperationException("Simulated back-channel logout failure.");
            return Task.CompletedTask;
        };

        try
        {
            await _factory.RunInScopeAsync(async sp =>
            {
                IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
                PasswordResetResult result =
                    await service.ResetPasswordAsync(UserId.Create(userId), "NewPassword123!");

                Assert.True(result.Success, result.ErrorMessage);
                Assert.False(string.IsNullOrWhiteSpace(result.WarningMessage));
            });
        }
        finally
        {
            _factory.BackChannelLogout.OnSendAsync = null;
        }

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser? user = await userManager.FindByIdAsync(userId);
            Assert.NotNull(user);
            Assert.False(await userManager.CheckPasswordAsync(user!, "Password123!"));
            Assert.True(await userManager.CheckPasswordAsync(user, "NewPassword123!"));

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            Assert.Empty(grantDb.PersistedGrants.Where(g => g.SubjectId == userId));

            ApplicationDbContext appDb = sp.GetRequiredService<ApplicationDbContext>();
            List<AuditLogEntry> audits = await appDb.AuditLogEntries
                .AsNoTracking()
                .Where(a => a.TargetId == userId
                            && (a.Action == AuditAction.ResetPassword ||
                                a.Action == AuditAction.SendBackChannelLogout))
                .ToListAsync();

            Assert.Single(audits, a => a.Action == AuditAction.ResetPassword
                                       && a.Outcome == AuditOutcome.Succeeded);
            Assert.Single(audits, a => a.Action == AuditAction.SendBackChannelLogout
                                       && a.Outcome == AuditOutcome.Failed
                                       && a.ReasonCode == AuditReasonCode.NotificationFailure);
        });
    }

    [Fact]
    public async Task Should_SucceedWithoutWarning_When_ResetPasswordWithZeroPersistedGrants()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reset-no-grants");
            userId = user.Id;

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            PasswordResetResult result =
                await service.ResetPasswordAsync(UserId.Create(user.Id), "NewPassword123!");

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Null(result.WarningMessage);
        });

        LogoutNotificationContext notification = Assert.Single(
            _factory.BackChannelLogout.Calls, c => c.SubjectId == userId);
        Assert.Empty(notification.ClientIds);
    }

    [Fact]
    public async Task Should_SetAPersistentLockout_When_SuspendUserWithExistingUser()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "suspended");
            userId = user.Id;

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserSuspendResult result =
                await service.SuspendUserAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create("another-administrator")));

            Assert.True(result.Success, result.ErrorMessage);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser? user = await userManager.FindByIdAsync(userId);

            Assert.NotNull(user);
            Assert.True(user!.LockoutEnd > DateTimeOffset.UtcNow);
        });
    }

    [Fact]
    public async Task Should_ReturnTheCurrentNotFoundResult_When_SuspendUserWithMissingUser()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserSuspendResult result = await service.SuspendUserAsync(
                new UserActionContext(UserId.Create($"missing-{Guid.NewGuid():N}"),
                    UserId.Create("another-administrator")));

            Assert.False(result.Success);
            Assert.Equal("User not found.", result.ErrorMessage);
        });
    }

    [Fact]
    public async Task Should_RemoveTheUserAndTheirPersistedGrants_When_DeleteUserWithExistingUser()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "deleted");
            userId = user.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-delete-grant",
                Type = "user_consent",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(1),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDeleteResult result =
                await service.DeleteUserAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create("another-administrator")));

            Assert.True(result.Success, result.ErrorMessage);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();

            Assert.Null(await userManager.FindByIdAsync(userId));
            Assert.Empty(grantDb.PersistedGrants.Where(grant => grant.SubjectId == userId));
        });
    }

    [Fact]
    public async Task Should_DeleteWithSingleSetBasedCommandWithoutReadingRows_When_DeleteUserWithMultiplePersistedGrants()
    {
        string tag = Guid.NewGuid().ToString("N");
        string targetUserId = string.Empty;
        string otherUserId = string.Empty;
        string largePayload = new string('x', 4096);

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser targetUser = await CreateUserAsync(userManager, tag, "delete-bulk-target");
            ApplicationUser otherUser = await CreateUserAsync(userManager, tag, "delete-bulk-other");
            targetUserId = targetUser.Id;
            otherUserId = otherUser.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.AddRange(
                new PersistedGrant
                {
                    Key = $"{tag}-target-grant-1",
                    Type = "refresh_token",
                    ClientId = $"{tag}-client-1",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = largePayload
                },
                new PersistedGrant
                {
                    Key = $"{tag}-target-grant-2",
                    Type = "user_consent",
                    ClientId = $"{tag}-client-2",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = largePayload
                },
                new PersistedGrant
                {
                    Key = $"{tag}-target-grant-3",
                    Type = "reference_token",
                    ClientId = $"{tag}-client-3",
                    SubjectId = targetUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = largePayload
                },
                new PersistedGrant
                {
                    Key = $"{tag}-other-grant-1",
                    Type = "refresh_token",
                    ClientId = $"{tag}-client-1",
                    SubjectId = otherUser.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = largePayload
                });
            await grantDb.SaveChangesAsync();
        });

        _factory.PersistedGrantCommands.Reset();

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDeleteResult result =
                await service.DeleteUserAsync(new UserActionContext(UserId.Create(targetUserId),
                    UserId.Create("another-administrator")));

            Assert.True(result.Success, result.ErrorMessage);
        });

        Assert.Equal(0, _factory.PersistedGrantCommands.ReadCount);
        var persistedGrantDeletes = _factory.PersistedGrantCommands.Commands
            .Where(command => command.Contains("DELETE FROM \"PersistedGrants\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(persistedGrantDeletes);
        Assert.Contains("WHERE", persistedGrantDeletes[0], StringComparison.OrdinalIgnoreCase);

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();

            Assert.Null(await userManager.FindByIdAsync(targetUserId));
            Assert.NotNull(await userManager.FindByIdAsync(otherUserId));
            Assert.Empty(grantDb.PersistedGrants.Where(grant => grant.SubjectId == targetUserId));
            Assert.Single(grantDb.PersistedGrants.Where(grant => grant.SubjectId == otherUserId));
        });
    }

    [Fact]
    public async Task Should_StillDeleteTheUserAndReturnSuccess_When_DeleteUserWithGrantCleanupFailure()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "delete-cleanup-failure");
            userId = user.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-cleanup-failure-grant",
                Type = "user_consent",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(1),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();

            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            await grantDb.DisposeAsync();

            UserDeleteResult result =
                await service.DeleteUserAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create("another-administrator")));

            Assert.True(result.Success, result.ErrorMessage);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();

            Assert.Null(await userManager.FindByIdAsync(userId));
            Assert.Single(grantDb.PersistedGrants.Where(grant => grant.SubjectId == userId));
        });
    }

    [Fact]
    public Task Should_RejectClaimAddition_When_UnknownUser() => _factory.RunInScopeAsync(async sp =>
    {
        var service = sp.GetRequiredService<IUserDetailsService>();
        var result = await service.AddClaimAsync(UserId.Create(Guid.NewGuid().ToString()), new UserClaim("dept", "Sales"));
        Assert.False(result.Success);
        Assert.Equal("User not found.", result.ErrorMessage);
    });

    [Fact]
    public Task Should_RejectRoleRemoval_When_UnknownUser() => _factory.RunInScopeAsync(async sp =>
    {
        var service = sp.GetRequiredService<IUserDetailsService>();
        var result = await service.RemoveRoleAsync(UserId.Create(Guid.NewGuid().ToString()), "Reader");
        Assert.False(result.Success);
        Assert.Equal("User not found.", result.ErrorMessage);
    });

    [Fact]
    public Task Should_RejectAccessRevocation_When_UnknownUser() => _factory.RunInScopeAsync(async sp =>
    {
        var service = sp.GetRequiredService<IUserDetailsService>();
        var result = await service.RevokeUserAccessAsync(new UserActionContext(UserId.Create(Guid.NewGuid().ToString()), null));
        Assert.False(result.Success);
        Assert.Equal("User not found.", result.ErrorMessage);
    });

    [Fact]
    public async Task Should_StayWithinReducedQueryBudget_When_GetUserDetails()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;
        string roleA = $"A-{tag}-budget";
        string roleB = $"B-{tag}-budget";

        await _factory.RunInScopeAsync(async sp =>
        {
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            await roleManager.CreateAsync(new IdentityRole(roleA));
            await roleManager.CreateAsync(new IdentityRole(roleB));

            ApplicationUser user = await CreateUserAsync(userManager, tag, "query-budget");
            userId = user.Id;
            await userManager.AddToRoleAsync(user, roleB);
            await userManager.AddToRoleAsync(user, roleA);
            await userManager.AddClaimAsync(user, new Claim("dept", "Finance"));
            await userManager.AddClaimAsync(user, new Claim("office", "Dublin"));

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.AddRange(
                new PersistedGrant
                {
                    Key = $"{tag}-budget-grant-1",
                    Type = "refresh_token",
                    ClientId = $"{tag}-client-1",
                    SubjectId = user.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = "{}"
                },
                new PersistedGrant
                {
                    Key = $"{tag}-budget-grant-2",
                    Type = "user_consent",
                    ClientId = $"{tag}-client-2",
                    SubjectId = user.Id,
                    CreationTime = DateTime.UtcNow,
                    Expiration = DateTime.UtcNow.AddDays(1),
                    Data = "{}"
                });
            await grantDb.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ConfigurationDbCommandCounter identityCapture = _factory.IdentityCommands.BeginCapture();
            ConfigurationDbCommandCounter grantCapture = _factory.PersistedGrantCommands.BeginCapture();

            UserDetailsModel? details =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create(userId), null));

            Assert.NotNull(details);
            Assert.Equal(2, details!.PersistedGrantCount);
            Assert.Equal(new[] { roleA, roleB }, details.AssignedRoles);
            Assert.Equal(2, details.Claims.Count);
            Assert.True(identityCapture.ReadCount <= 2,
                $"Expected at most 2 IdentityDb reads, got {identityCapture.ReadCount}.");
            Assert.Equal(1, grantCapture.ReadCount);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            ConfigurationDbCommandCounter identityCapture = _factory.IdentityCommands.BeginCapture();

            UserDetailsModel? missing =
                await service.GetUserDetailsAsync(new UserActionContext(UserId.Create("missing-budget-user"), null));

            Assert.Null(missing);
            Assert.Equal(1, identityCapture.ReadCount);
        });
    }

    [Fact]
    public async Task Should_RunSingleIdentityQueryAndZeroGrantQueries_When_ResetPasswordPageLoads()
    {
        string tag = Guid.NewGuid().ToString("N");
        string userId = string.Empty;
        string expectedFullName = $"{tag} User reset-budget";

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = await CreateUserAsync(userManager, tag, "reset-budget");
            userId = user.Id;

            PersistedGrantDbContext grantDb = sp.GetRequiredService<PersistedGrantDbContext>();
            grantDb.PersistedGrants.Add(new PersistedGrant
            {
                Key = $"{tag}-reset-budget-grant",
                Type = "refresh_token",
                ClientId = $"{tag}-client",
                SubjectId = user.Id,
                CreationTime = DateTime.UtcNow,
                Expiration = DateTime.UtcNow.AddDays(1),
                Data = "{}"
            });
            await grantDb.SaveChangesAsync();
        });

        _factory.IdentityCommands.Reset();
        _factory.PersistedGrantCommands.Reset();

        using HttpClient client = _factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync($"/Admin/Users/ResetPassword/{userId}");

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync();
        Assert.Contains(expectedFullName, html);
        Assert.Equal(1, _factory.IdentityCommands.ReadCount);
        Assert.Equal(0, _factory.PersistedGrantCommands.ReadCount);
    }
}
