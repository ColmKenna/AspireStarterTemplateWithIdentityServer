using System.Diagnostics;
using System.Net;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Task02;

[Collection(Task02SqlServerCollection.Name)]
public sealed class SecurityStampValidatorSqlServerTests
{
    private readonly Task02SqlServerFactory _factory;

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public SecurityStampValidatorSqlServerTests(Task02SqlServerFactory factory, Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        _factory = factory;
        _factory.BackChannelLogout.Reset();
    }

    [Fact]
    public async Task Should_ResolveScalarSecurityStampValidator_When_DiContainer()
    {
        await _factory.RunInScopeAsync(services =>
        {
            ISecurityStampValidator validator = services.GetRequiredService<ISecurityStampValidator>();
            Assert.IsType<ScalarSecurityStampValidator>(validator);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Should_ExecuteSingleScalarReadWithoutSetCookie_When_MultiRoleSessionWithSteadyStateRequests()
    {
        string tag = Guid.NewGuid().ToString("N");
        string email = $"multirole-{tag}@example.com";
        const string password = "Password123!";
        string[] extraRoles = [$"RoleA-{tag}", $"RoleB-{tag}", $"RoleC-{tag}", $"RoleD-{tag}"];

        await _factory.RunInScopeAsync(async services =>
        {
            RoleManager<IdentityRole> roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
            UserManager<ApplicationUser> userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

            foreach (string role in extraRoles)
            {
                Assert.True((await roleManager.CreateAsync(new IdentityRole(role))).Succeeded);
            }

            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true
            };
            Assert.True((await userManager.CreateAsync(user, password)).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(user, Config.SysAdminRole)).Succeeded);
            foreach (string role in extraRoles)
            {
                Assert.True((await userManager.AddToRoleAsync(user, role)).Succeeded);
            }
        });

        using HttpClient client = _factory.CreateHttpsClient();
        await SignInAsync(client, email, password);

        // Warm-up request warms JIT/EF query plan and populates the security stamp cache
        // with a single IdentityDb scalar read.
        _factory.IdentityCommands.Reset();
        HttpResponseMessage warmup = await client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.OK, warmup.StatusCode);
        Assert.Equal(1, _factory.IdentityCommands.ReadCount);

        const int iterations = 20;
        var latenciesMs = new List<double>(iterations);
        var readCounts = new List<int>(iterations);
        int setCookieResponses = 0;

        for (int i = 0; i < iterations; i++)
        {
            _factory.IdentityCommands.Reset();
            var sw = Stopwatch.StartNew();
            HttpResponseMessage response = await client.GetAsync("/Admin/Clients");
            sw.Stop();

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            if (response.Headers.Contains("Set-Cookie"))
            {
                setCookieResponses++;
            }

            readCounts.Add(_factory.IdentityCommands.ReadCount);
            latenciesMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        latenciesMs.Sort();
        double avgMs = latenciesMs.Average();
        double medianMs = latenciesMs[latenciesMs.Count / 2];
        _output.WriteLine(
            $"MultiRole (5 roles) GET /Admin/Clients x{iterations}: IdentityDb reads/req={readCounts.Min()}..{readCounts.Max()}, Set-Cookie responses={setCookieResponses}/{iterations}, avg={avgMs:F2}ms, median={medianMs:F2}ms");

        Assert.Equal(0, setCookieResponses);
        Assert.All(readCounts, count => Assert.Equal(0, count));
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_AddRole()
    {
        string tag = Guid.NewGuid().ToString("N");
        string newRole = $"AddedRole-{tag}";
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"add-role-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                RoleManager<IdentityRole> roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
                Assert.True((await roleManager.CreateAsync(new IdentityRole(newRole))).Succeeded);

                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                RoleChangeResult result = await service.AddRoleAsync(UserId.Create(userId), newRole);
                Assert.True(result.Success);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_RemoveRole()
    {
        string tag = Guid.NewGuid().ToString("N");
        string extraRole = $"RemovableRole-{tag}";
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"remove-role-{tag}@example.com", extraRole);
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                RoleChangeResult result = await service.RemoveRoleAsync(UserId.Create(userId), extraRole);
                Assert.True(result.Success);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_AddClaim()
    {
        string tag = Guid.NewGuid().ToString("N");
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"add-claim-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                ClaimChangeResult result = await service.AddClaimAsync(
                    UserId.Create(userId),
                    new UserClaim("department", "security"));
                Assert.True(result.Success);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_RemoveClaim()
    {
        string tag = Guid.NewGuid().ToString("N");
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"remove-claim-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                ClaimChangeResult added = await service.AddClaimAsync(
                    UserId.Create(userId),
                    new UserClaim("department", "security"));
                Assert.True(added.Success);
            });

            // Re-sign in with the new security stamp after AddClaimAsync, then test RemoveClaimAsync.
            using HttpClient freshClient = _factory.CreateHttpsClient();
            await SignInAsync(freshClient, $"remove-claim-{tag}@example.com", "Password123!");
            Assert.Equal(HttpStatusCode.OK, (await freshClient.GetAsync("/Admin/Clients")).StatusCode);

            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                ClaimChangeResult removed = await service.RemoveClaimAsync(
                    UserId.Create(userId),
                    new UserClaim("department", "security"));
                Assert.True(removed.Success);
            });

            await AssertRedirectsToLoginAsync(freshClient);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_ResetPassword()
    {
        string tag = Guid.NewGuid().ToString("N");
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"reset-pwd-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                PasswordResetResult result = await service.ResetPasswordAsync(
                    UserId.Create(userId),
                    "NewPassword456!");
                Assert.True(result.Success);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_DeleteUser()
    {
        string tag = Guid.NewGuid().ToString("N");
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"delete-user-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IUserDetailsService service = services.GetRequiredService<IUserDetailsService>();
                UserDeleteResult result = await service.DeleteUserAsync(
                    new UserActionContext(UserId.Create(userId), UserId.Create("another-administrator")));
                Assert.True(result.Success);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_ImmediatelyRejectPreviousCookie_When_RotateSecurityStamp()
    {
        string tag = Guid.NewGuid().ToString("N");
        (string userId, HttpClient client) = await CreateSignedInAdminAsync($"rotate-stamp-{tag}@example.com");
        using (client)
        {
            await _factory.RunInScopeAsync(async services =>
            {
                IIdentityUserAdministrationStore store = services.GetRequiredService<IIdentityUserAdministrationStore>();
                SecurityStampRotationOutcome outcome = await store.RotateSecurityStampAsync(
                    new UserActionContext(UserId.Create(userId), UserId.Create("another-administrator")));
                Assert.Equal(SecurityStampRotationStatus.Succeeded, outcome.Status);
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    [Fact]
    public async Task Should_RotateSecurityStampsWithChunkedExecuteUpdateAndRejectCookie_When_DeleteRole()
    {
        string tag = Guid.NewGuid().ToString("N");
        string extraRole = $"SqlServerDeleteRole-{tag}";
        (string signedInUserId, HttpClient client) =
            await CreateSignedInAdminAsync($"delete-role-sql-{tag}@example.com", extraRole);

        using (client)
        {
            string secondMemberId = string.Empty;
            string unaffectedUserId = string.Empty;
            string roleId = string.Empty;
            string signedInStampBefore = string.Empty;
            string signedInConcurrencyBefore = string.Empty;
            string secondStampBefore = string.Empty;
            string secondConcurrencyBefore = string.Empty;
            string unaffectedStampBefore = string.Empty;
            string unaffectedConcurrencyBefore = string.Empty;

            await _factory.RunInScopeAsync(async services =>
            {
                var dbContext = services.GetRequiredService<ApplicationDbContext>();
                var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();
                var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

                IdentityRole role = (await roleManager.FindByNameAsync(extraRole))!;
                roleId = role.Id;

                var secondMember = new ApplicationUser
                {
                    UserName = $"delete-role-member2-{tag}@example.com",
                    Email = $"delete-role-member2-{tag}@example.com",
                    EmailConfirmed = true
                };
                var unaffected = new ApplicationUser
                {
                    UserName = $"delete-role-other-{tag}@example.com",
                    Email = $"delete-role-other-{tag}@example.com",
                    EmailConfirmed = true
                };
                Assert.True((await userManager.CreateAsync(secondMember, "Password123!")).Succeeded);
                Assert.True((await userManager.CreateAsync(unaffected, "Password123!")).Succeeded);
                Assert.True((await userManager.AddToRoleAsync(secondMember, extraRole)).Succeeded);

                secondMemberId = secondMember.Id;
                unaffectedUserId = unaffected.Id;

                ApplicationUser signedInUser = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == signedInUserId);
                signedInStampBefore = signedInUser.SecurityStamp!;
                signedInConcurrencyBefore = signedInUser.ConcurrencyStamp!;
                secondStampBefore = secondMember.SecurityStamp!;
                secondConcurrencyBefore = secondMember.ConcurrencyStamp!;
                unaffectedStampBefore = unaffected.SecurityStamp!;
                unaffectedConcurrencyBefore = unaffected.ConcurrencyStamp!;
            });

            await _factory.RunInScopeAsync(async services =>
            {
                var dbContext = services.GetRequiredService<ApplicationDbContext>();
                var store = services.GetRequiredService<IRoleAdministrationStore>();

                dbContext.ChangeTracker.Clear();
                _factory.IdentityCommands.Reset();

                var deleted = await store.DeleteRoleAsync(RoleId.Create(roleId), Config.SysAdminRole);

                Assert.Equal(RoleDeleteOutcome.Succeeded, deleted.Status);
                Assert.Equal(2, deleted.AffectedUserIds.Count);
                Assert.Empty(dbContext.ChangeTracker.Entries<ApplicationUser>());

                // Only 2 SELECT statements: FindByIdAsync on AspNetRoles and distinct UserIds from AspNetUserRoles.
                // No per-user FindByNameAsync/FindByEmailAsync reads from UserManager.UpdateSecurityStampAsync.
                Assert.Equal(2, _factory.IdentityCommands.ReadCount);

                ApplicationUser signedInAfter = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == signedInUserId);
                ApplicationUser secondAfter = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == secondMemberId);
                ApplicationUser unaffectedAfter = await dbContext.Users.AsNoTracking().SingleAsync(u => u.Id == unaffectedUserId);

                Assert.False(string.IsNullOrWhiteSpace(signedInAfter.SecurityStamp));
                Assert.False(string.IsNullOrWhiteSpace(secondAfter.SecurityStamp));
                Assert.NotEqual(signedInStampBefore, signedInAfter.SecurityStamp);
                Assert.NotEqual(signedInConcurrencyBefore, signedInAfter.ConcurrencyStamp);
                Assert.NotEqual(secondStampBefore, secondAfter.SecurityStamp);
                Assert.NotEqual(secondConcurrencyBefore, secondAfter.ConcurrencyStamp);
                Assert.Equal(unaffectedStampBefore, unaffectedAfter.SecurityStamp);
                Assert.Equal(unaffectedConcurrencyBefore, unaffectedAfter.ConcurrencyStamp);
                Assert.Null(await dbContext.Roles.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roleId));
            });

            await AssertRedirectsToLoginAsync(client);
        }
    }

    private async Task<(string UserId, HttpClient Client)> CreateSignedInAdminAsync(
        string email,
        string? extraRole = null)
    {
        const string password = "Password123!";
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async services =>
        {
            UserManager<ApplicationUser> userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
            RoleManager<IdentityRole> roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

            var user = new ApplicationUser
            {
                UserName = email,
                Email = email,
                EmailConfirmed = true
            };
            Assert.True((await userManager.CreateAsync(user, password)).Succeeded);
            Assert.True((await userManager.AddToRoleAsync(user, Config.SysAdminRole)).Succeeded);

            if (!string.IsNullOrWhiteSpace(extraRole))
            {
                Assert.True((await roleManager.CreateAsync(new IdentityRole(extraRole))).Succeeded);
                Assert.True((await userManager.AddToRoleAsync(user, extraRole)).Succeeded);
            }

            userId = user.Id;
        });

        HttpClient client = _factory.CreateHttpsClient();
        await SignInAsync(client, email, password);

        HttpResponseMessage before = await client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        return (userId, client);
    }

    private static async Task AssertRedirectsToLoginAsync(HttpClient client)
    {
        HttpResponseMessage after = await client.GetAsync("/Admin/Clients");
        Assert.Equal(HttpStatusCode.Redirect, after.StatusCode);
        Assert.StartsWith("/Account/Login", after.Headers.Location?.PathAndQuery, StringComparison.Ordinal);
    }

    private static async Task SignInAsync(HttpClient client, string username, string password)
    {
        HttpResponseMessage loginPage = await client.GetAsync("/Account/Login");
        loginPage.EnsureSuccessStatusCode();
        IHtmlDocument document = await new HtmlParser().ParseDocumentAsync(await loginPage.Content.ReadAsStringAsync());
        string? token = document.QuerySelector("input[name='__RequestVerificationToken']")?.GetAttribute("value");
        Assert.False(string.IsNullOrWhiteSpace(token));

        HttpResponseMessage response = await client.PostAsync("/Account/Login", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token!,
                ["Input.Username"] = username,
                ["Input.Password"] = password
            }));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    }
}
