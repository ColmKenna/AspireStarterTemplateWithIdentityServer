using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

/// <summary>
///     Verifies TASK-04 audit coverage for the Users services: <see cref="UserCreateService" />
///     and <see cref="UserListService.UnlockUserAsync" /> (neither previously injected
///     <see cref="IAuditWriter" /> at all), plus the previously success-only
///     <see cref="UserDetailsService" /> denial paths.
/// </summary>
public class UserAuditCoverageTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public UserAuditCoverageTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task<ApplicationUser> CreateUserAsync(string tag, string suffix)
    {
        ApplicationUser? user = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            user = new ApplicationUser
            {
                UserName = $"{tag}-user-{suffix}",
                Email = $"{tag}-{suffix}@example.com",
                FullName = $"{tag} User {suffix}"
            };
            IdentityResult result = await userManager.CreateAsync(user, "Password123!");
            Assert.True(result.Succeeded);
        });
        return user!;
    }

    private async Task<AuditLogEntry> GetSingleAuditEntryAsync(string category, string action, string targetId)
    {
        AuditLogEntry? found = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            found = db.AuditLogEntries.Single(e =>
                e.Category == category && e.Action == action && e.TargetId == targetId);
            await Task.CompletedTask;
        });
        return found!;
    }

    private async Task<AuditLogEntry> GetSingleAuditEntryByTargetNameAsync(string category, string action,
        string targetName)
    {
        AuditLogEntry? found = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            found = db.AuditLogEntries.Single(e =>
                e.Category == category && e.Action == action && e.TargetName == targetName);
            await Task.CompletedTask;
        });
        return found!;
    }

    [Fact]
    public async Task CreateUserAsync_ValidInput_WritesSucceededAuditEvent()
    {
        string tag = $"user-audit-create-{Guid.NewGuid():N}";
        var input = new UserCreateInputModel
        {
            UserName = $"{tag}-username",
            Email = $"{tag}-email@example.com",
            FullName = $"{tag} Full Name",
            Password = "Password123!",
            ConfirmPassword = "Password123!"
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserCreateService service = sp.GetRequiredService<IUserCreateService>();
            UserCreateResult result = await service.CreateUserAsync(input);
            Assert.True(result.Success);
        });

        AuditLogEntry entry =
            await GetSingleAuditEntryByTargetNameAsync(AuditCategory.User, AuditAction.Create, input.UserName);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Fact]
    public async Task CreateUserAsync_DuplicateEmail_WritesDeniedAuditEvent()
    {
        string tag = $"user-audit-dup-{Guid.NewGuid():N}";
        string email = $"{tag}-email@example.com";

        var firstInput = new UserCreateInputModel
        {
            UserName = $"{tag}-first",
            Email = email,
            Password = "Password123!",
            ConfirmPassword = "Password123!"
        };
        var duplicateInput = new UserCreateInputModel
        {
            UserName = $"{tag}-second",
            Email = email,
            Password = "Password123!",
            ConfirmPassword = "Password123!"
        };

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserCreateService service = sp.GetRequiredService<IUserCreateService>();
            UserCreateResult first = await service.CreateUserAsync(firstInput);
            Assert.True(first.Success);

            UserCreateResult duplicate = await service.CreateUserAsync(duplicateInput);
            Assert.False(duplicate.Success);
        });

        AuditLogEntry entry =
            await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Create, duplicateInput.UserName);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
    }

    [Fact]
    public async Task UnlockUserAsync_UserNotFound_WritesDeniedAuditEvent()
    {
        string missingId = $"user-audit-unlock-missing-{Guid.NewGuid():N}";

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(missingId));
            Assert.Equal(UserUnlockStatus.NotFound, result.Status);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, missingId);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, entry.ReasonCode);
    }

    [Fact]
    public async Task UnlockUserAsync_ExistingUser_WritesSucceededAuditEvent()
    {
        string tag = $"user-audit-unlock-{Guid.NewGuid():N}";
        ApplicationUser user = await CreateUserAsync(tag, "locked");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(user.Id));
            Assert.Equal(UserUnlockStatus.Succeeded, result.Status);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, user.Id);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
    }

    [Fact]
    public async Task DetailsService_UnlockUserAsync_UserNotFound_WritesDeniedAuditEvent()
    {
        string missingId = $"user-details-audit-unlock-missing-{Guid.NewGuid():N}";

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(missingId));
            Assert.Equal(UserUnlockStatus.NotFound, result.Status);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, missingId);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.NotFound, entry.ReasonCode);
    }

    [Fact]
    public async Task DetailsService_UnlockUserAsync_ExistingUser_WritesSucceededAuditEvent()
    {
        string tag = $"user-details-audit-unlock-{Guid.NewGuid():N}";
        ApplicationUser user = await CreateUserAsync(tag, "locked");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserUnlockResult result = await service.UnlockUserAsync(UserId.Create(user.Id));
            Assert.Equal(UserUnlockStatus.Succeeded, result.Status);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, user.Id);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Fact]
    public async Task RemoveRoleAsync_SoleHolderOfOrdinaryRole_WritesSucceededAuditEvent()
    {
        // Uses a custom (non-SysAdmin) role: the seeded default SysAdmin account (created at
        // every app startup by SeedSysAdminAsync) would otherwise be a second SysAdmin holder
        // and defeat a same-role "sole holder" scenario.
        string tag = $"user-audit-lastrole-{Guid.NewGuid():N}";
        string roleName = $"{tag}-role";
        string soleHolderId = string.Empty;

        // Role creation, user creation, and AddToRoleAsync must share one DbContext instance:
        // UserManager.AddToRoleAsync ultimately Attach()es the passed-in user, which throws if
        // that same key is already tracked by a different ApplicationUser instance in a
        // different scope's context.
        await _factory.RunInScopeAsync(async sp =>
        {
            RoleManager<IdentityRole> roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();
            await roleManager.CreateAsync(new IdentityRole(roleName));

            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var soleHolder = new ApplicationUser
            {
                UserName = $"{tag}-user-sole-holder",
                Email = $"{tag}-sole-holder@example.com",
                FullName = $"{tag} Sole Holder"
            };
            IdentityResult createResult = await userManager.CreateAsync(soleHolder, "Password123!");
            Assert.True(createResult.Succeeded);
            soleHolderId = soleHolder.Id;

            await userManager.AddToRoleAsync(soleHolder, roleName);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            RoleChangeResult result = await service.RemoveRoleAsync(UserId.Create(soleHolderId), roleName);
            Assert.True(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.RemoveRole, soleHolderId);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResetTwoFactorAsync_TurnsItOffForOthersOnly_AndWritesAuditEvent(bool isSelf)
    {
        ApplicationUser user = await CreateUserAsync($"user-audit-2fa-{Guid.NewGuid():N}", "target");
        string? oldKey = null;
        await _factory.RunInScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser stored = (await users.FindByIdAsync(user.Id))!;
            await users.ResetAuthenticatorKeyAsync(stored);
            await users.SetTwoFactorEnabledAsync(stored, true);
            oldKey = await users.GetAuthenticatorKeyAsync(stored);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            TwoFactorResetResult result = await sp.GetRequiredService<IUserDetailsService>().ResetTwoFactorAsync(
                new UserActionContext(UserId.Create(user.Id), UserId.Create(isSelf ? user.Id : "another-admin")));
            Assert.Equal(!isSelf, result.Success);
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser stored = (await users.FindByIdAsync(user.Id))!;
            Assert.Equal(isSelf, stored.TwoFactorEnabled);
            Assert.Equal(isSelf, oldKey == await users.GetAuthenticatorKeyAsync(stored));
        });
        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.ResetTwoFactor, user.Id);
        Assert.Equal(isSelf ? AuditOutcome.Denied : AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(isSelf ? AuditReasonCode.SelfAction : AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Fact]
    public async Task ResetTwoFactorAsync_UserNotFound_WritesDeniedAuditEvent()
    {
        string missingId = $"missing-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(async sp =>
        {
            TwoFactorResetResult result = await sp.GetRequiredService<IUserDetailsService>().ResetTwoFactorAsync(
                new UserActionContext(UserId.Create(missingId), null));
            Assert.Equal("User not found.", result.ErrorMessage);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.ResetTwoFactor, missingId);
        Assert.Equal(AuditReasonCode.NotFound, entry.ReasonCode);
    }

    [Fact]
    public async Task RevokeUserAccessAsync_SelfRevoke_WritesDeniedAuditEventWithSelfActionReason()
    {
        string tag = $"user-audit-selfrevoke-{Guid.NewGuid():N}";
        ApplicationUser user = await CreateUserAsync(tag, "self");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserAccessRevokeResult result =
                await service.RevokeUserAccessAsync(new UserActionContext(UserId.Create(user.Id),
                    UserId.Create(user.Id)));
            Assert.False(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.RevokeUserAccess, user.Id);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.SelfAction, entry.ReasonCode);
    }

    [Fact]
    public async Task RevokeUserAccessAsync_ByAnotherAdmin_WritesSucceededAuditEvent()
    {
        string tag = $"user-audit-revoke-{Guid.NewGuid():N}";
        ApplicationUser target = await CreateUserAsync(tag, "target");
        ApplicationUser admin = await CreateUserAsync(tag, "admin");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserAccessRevokeResult result =
                await service.RevokeUserAccessAsync(new UserActionContext(UserId.Create(target.Id),
                    UserId.Create(admin.Id)));
            Assert.True(result.Success);
        });

        AuditLogEntry entry =
            await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.RevokeUserAccess, target.Id);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
    }

    [Fact]
    public async Task UnlockUserAsync_UnexpectedPersistenceFailure_WritesFailedAuditEventAndRethrows()
    {
        string targetId = $"user-audit-failure-{Guid.NewGuid():N}";

        await Assert.ThrowsAnyAsync<Exception>(() => _factory.RunInScopeAsync(async sp =>
        {
            IUserListService service = sp.GetRequiredService<IUserListService>();
            await sp.GetRequiredService<ApplicationDbContext>().DisposeAsync();
            await service.UnlockUserAsync(UserId.Create(targetId));
        }));

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, targetId);
        Assert.Equal(AuditOutcome.Failed, entry.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, entry.ReasonCode);
    }

    [Fact]
    public async Task DetailsService_UnlockUserAsync_UnexpectedPersistenceFailure_WritesFailedAuditEventAndRethrows()
    {
        string targetId = $"user-details-audit-failure-{Guid.NewGuid():N}";

        await Assert.ThrowsAnyAsync<Exception>(() => _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            await sp.GetRequiredService<ApplicationDbContext>().DisposeAsync();
            await service.UnlockUserAsync(UserId.Create(targetId));
        }));

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.Unlock, targetId);
        Assert.Equal(AuditOutcome.Failed, entry.Outcome);
        Assert.Equal(AuditReasonCode.PersistenceFailure, entry.ReasonCode);
    }

    [Fact]
    public async Task SuspendUserAsync_ByAnotherAdmin_WritesSucceededAuditEvent()
    {
        string tag = $"user-audit-suspend-{Guid.NewGuid():N}";
        ApplicationUser target = await CreateUserAsync(tag, "target");
        ApplicationUser admin = await CreateUserAsync(tag, "admin");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserSuspendResult result =
                await service.SuspendUserAsync(new UserActionContext(UserId.Create(target.Id),
                    UserId.Create(admin.Id)));
            Assert.True(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.SuspendUser, target.Id);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Fact]
    public async Task SuspendUserAsync_SelfSuspend_WritesDeniedAuditEventWithSelfActionReason()
    {
        string tag = $"user-audit-selfsuspend-{Guid.NewGuid():N}";
        ApplicationUser user = await CreateUserAsync(tag, "self");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserSuspendResult result =
                await service.SuspendUserAsync(new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));
            Assert.False(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.SuspendUser, user.Id);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.SelfAction, entry.ReasonCode);
    }

    [Fact]
    public async Task DeleteUserAsync_ByAnotherAdmin_WritesSucceededAuditEvent()
    {
        string tag = $"user-audit-del-{Guid.NewGuid():N}";
        ApplicationUser target = await CreateUserAsync(tag, "target");
        ApplicationUser admin = await CreateUserAsync(tag, "admin");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDeleteResult result =
                await service.DeleteUserAsync(new UserActionContext(UserId.Create(target.Id), UserId.Create(admin.Id)));
            Assert.True(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.DeleteUser, target.Id);
        Assert.Equal(AuditOutcome.Succeeded, entry.Outcome);
        Assert.Equal(AuditReasonCode.Succeeded, entry.ReasonCode);
    }

    [Fact]
    public async Task DeleteUserAsync_SelfDelete_WritesDeniedAuditEventWithSelfActionReason()
    {
        string tag = $"user-audit-selfdel-{Guid.NewGuid():N}";
        ApplicationUser user = await CreateUserAsync(tag, "self");

        await _factory.RunInScopeAsync(async sp =>
        {
            IUserDetailsService service = sp.GetRequiredService<IUserDetailsService>();
            UserDeleteResult result =
                await service.DeleteUserAsync(new UserActionContext(UserId.Create(user.Id), UserId.Create(user.Id)));
            Assert.False(result.Success);
        });

        AuditLogEntry entry = await GetSingleAuditEntryAsync(AuditCategory.User, AuditAction.DeleteUser, user.Id);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.SelfAction, entry.ReasonCode);
    }
}