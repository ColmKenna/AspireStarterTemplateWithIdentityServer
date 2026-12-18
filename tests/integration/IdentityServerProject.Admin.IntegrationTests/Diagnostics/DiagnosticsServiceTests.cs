using System.Security.Claims;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Services;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Services.Diagnostics;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Diagnostics;

/// <summary>
///     Exercises <see cref="DiagnosticsService" /> against the real (SQLite in-memory) DI container.
///     Covers the healthy path for all three stores plus signing key material; a genuine store
///     failure is exercised at the integration-test level instead (mocked IDiagnosticsService),
///     since forcing a connection failure against the shared test fixture isn't practical.
/// </summary>
public class DiagnosticsServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public DiagnosticsServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetDiagnosticsAsync_AllStoresConnectable_ReportsHealthyForEachStore()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.Equal(3, result.StoreHealth.Count);
            Assert.All(result.StoreHealth, s => Assert.True(s.IsHealthy));
            Assert.Contains(result.StoreHealth, s => s.Name == "Identity Store");
            Assert.Contains(result.StoreHealth, s => s.Name == "Configuration Store");
            Assert.Contains(result.StoreHealth, s => s.Name == "Operational Store");
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ReturnsActiveSigningKeyAndValidationKeys()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.False(string.IsNullOrWhiteSpace(result.SigningKeyId));
            Assert.False(string.IsNullOrWhiteSpace(result.SigningAlgorithm));

            Assert.NotEmpty(result.ActiveValidationKeys);
            Assert.Contains(result.ActiveValidationKeys, k => k.KeyId == result.SigningKeyId);
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_UserHoldingReservedClaim_IsReportedForRemediation()
    {
        // Written straight through UserManager, i.e. the way a claim could have arrived before the
        // admin editor started refusing reserved types.
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = $"{tag}-reserved-claim-holder",
                Email = $"{tag}@sales.local",
                FullName = "Reserved Claim Holder"
            };
            Assert.True((await userManager.CreateAsync(user, "Password123!")).Succeeded);

            // The role claim type this deployment actually authorizes on - Duende's
            // AddAspNetIdentity rewrites it to the JWT short form, so it is not ClaimTypes.Role.
            string roleClaimType =
                sp.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.RoleClaimType;
            await userManager.AddClaimAsync(user, new Claim(roleClaimType, Config.SysAdminRole));
            await userManager.AddClaimAsync(user, new Claim("dept", "Engineering"));

            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            ReservedClaimHolder holder = Assert.Single(result.ReservedClaimHolders, h => h.UserId == user.Id);
            Assert.Equal(roleClaimType, holder.ClaimType);
            Assert.Equal(Config.SysAdminRole, holder.ClaimValue);
            Assert.Equal(user.UserName, holder.UserName);

            // The ordinary claim on the same user must not be reported.
            Assert.DoesNotContain(result.ReservedClaimHolders, h => h.ClaimType == "dept");
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_OnlyOrdinaryClaims_ReportsNoReservedHolders()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = $"{tag}-ordinary-claim-holder",
                Email = $"{tag}@sales.local",
                FullName = "Ordinary Claim Holder"
            };
            Assert.True((await userManager.CreateAsync(user, "Password123!")).Succeeded);
            await userManager.AddClaimAsync(user, new Claim("team", "Platform"));

            IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
            DiagnosticsModel result = await service.GetDiagnosticsAsync();

            Assert.DoesNotContain(result.ReservedClaimHolders, h => h.UserId == user.Id);
        });
    }

    [Fact]
    public async Task ApplicationDbContext_ConfiguresUserClaimTypeMaxLengthAndCompositeIndex()
    {
        await _factory.RunInScopeAsync(sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            IEntityType? entityType = dbContext.Model.FindEntityType(typeof(IdentityUserClaim<string>));
            Assert.NotNull(entityType);

            IProperty? claimTypeProperty = entityType!.FindProperty(nameof(IdentityUserClaim<string>.ClaimType));
            Assert.NotNull(claimTypeProperty);
            Assert.Equal(450, claimTypeProperty!.GetMaxLength());

            IProperty? claimValueProperty = entityType.FindProperty(nameof(IdentityUserClaim<string>.ClaimValue));
            Assert.NotNull(claimValueProperty);
            Assert.Null(claimValueProperty!.GetMaxLength());

            IIndex? compositeIndex = entityType.GetIndexes().SingleOrDefault(i =>
                i.Properties.Select(p => p.Name).SequenceEqual(
                    new[] { nameof(IdentityUserClaim<string>.ClaimType), nameof(IdentityUserClaim<string>.UserId) }));
            Assert.NotNull(compositeIndex);
            Assert.Equal("IX_AspNetUserClaims_ClaimType_UserId", compositeIndex!.GetDatabaseName());

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task GetDiagnosticsAsync_ExceedingHolderLimit_CapsReturnedRowsAndReportsTotalCount()
    {
        string tag = Guid.NewGuid().ToString("N");

        await _factory.RunInScopeAsync(async sp =>
        {
            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            string roleClaimType =
                sp.GetRequiredService<IOptions<IdentityOptions>>().Value.ClaimsIdentity.RoleClaimType;

            var createdUsers = new List<ApplicationUser>();
            for (int i = 0; i < 5; i++)
            {
                var user = new ApplicationUser
                {
                    UserName = $"{tag}-capped-{i}",
                    Email = $"{tag}-{i}@sales.local",
                    FullName = $"Capped User {i}"
                };
                Assert.True((await userManager.CreateAsync(user, "Password123!")).Succeeded);
                await userManager.AddClaimAsync(user, new Claim(roleClaimType, Config.SysAdminRole));
                createdUsers.Add(user);
            }

            try
            {
                IDiagnosticsService service = sp.GetRequiredService<IDiagnosticsService>();
                DiagnosticsModel result = await service.GetDiagnosticsAsync(maxReservedClaimHolders: 2);

                Assert.Equal(2, result.ReservedClaimHolders.Count);
                Assert.True(result.TotalReservedClaimHolders >= 5);
                Assert.True(result.ReservedClaimHoldersTruncated);

                DiagnosticsModel dashboardResult = await service.GetDashboardDiagnosticsAsync();
                Assert.Equal(result.TotalReservedClaimHolders, dashboardResult.TotalReservedClaimHolders);
                Assert.Empty(dashboardResult.ReservedClaimHolders);
            }
            finally
            {
                foreach (ApplicationUser user in createdUsers)
                    await userManager.DeleteAsync(user);
            }
        });
    }

    [Fact]
    public async Task GetDashboardDiagnosticsAsync_CountsReservedClaimsWithoutFetchingHolderRows()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            var identityStore = new Mock<IIdentityDiagnosticsStore>();
            identityStore.Setup(s => s.CanConnectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
            identityStore.Setup(s => s.GetDistinctUserClaimTypesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { "dept", "ROLE", "AspNet.Identity.SecurityStamp" });
            identityStore.Setup(s => s.CountClaimHoldersAsync(
                    It.Is<IReadOnlyCollection<string>>(types =>
                        types.Count == 2 && types.Contains("ROLE") && types.Contains("AspNet.Identity.SecurityStamp")),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(325);

            var service = new DiagnosticsService(
                identityStore.Object,
                sp.GetRequiredService<ConfigurationDbContext>(),
                sp.GetRequiredService<PersistedGrantDbContext>(),
                sp.GetRequiredService<IKeyMaterialService>(),
                sp.GetRequiredService<ReservedClaimTypePolicy>(),
                NullLogger<DiagnosticsService>.Instance);

            DiagnosticsModel result = await service.GetDashboardDiagnosticsAsync();

            Assert.Equal(325, result.TotalReservedClaimHolders);
            Assert.Empty(result.ReservedClaimHolders);
            identityStore.Verify(
                s => s.CountClaimHoldersAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
                Times.Once);
            identityStore.Verify(
                s => s.GetClaimHoldersAsync(
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<int>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        });
    }
}