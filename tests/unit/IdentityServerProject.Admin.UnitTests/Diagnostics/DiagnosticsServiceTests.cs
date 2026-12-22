using Moq;
using System.Text;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Services.Diagnostics;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Xunit.Abstractions;

namespace IdentityServerProject.Admin.UnitTests.Diagnostics;

public class DiagnosticsServiceTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    private static ReservedClaimTypePolicy CreateReservedClaimPolicy() =>
        new(Options.Create(new IdentityOptions()));

    private static ConfigurationDbContext CreateConfigurationDbContext(
        Func<CancellationToken, Task<bool>>? canConnectHandler = null)
    {
        DbContextOptions<ConfigurationDbContext> options = new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;

        return new TestConfigurationDbContext(options, canConnectHandler)
        {
            StoreOptions = new ConfigurationStoreOptions()
        };
    }

    private static PersistedGrantDbContext CreatePersistedGrantDbContext(
        Func<CancellationToken, Task<bool>>? canConnectHandler = null)
    {
        DbContextOptions<PersistedGrantDbContext> options = new DbContextOptionsBuilder<PersistedGrantDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;

        return new TestPersistedGrantDbContext(options, canConnectHandler)
        {
            StoreOptions = new OperationalStoreOptions()
        };
    }

    private static SigningCredentials CreateTestSigningCredentials(string keyId = "test-kid")
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("super-secret-test-signing-key-1234567890"))
        {
            KeyId = keyId
        };
        return new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
    }

    [Fact]
    public async Task Should_RunAllFourLanesConcurrently_When_GetDiagnostics()
    {
        // Four-party synchronization barrier: all four independent lanes must enter concurrently
        // before any of them is allowed to complete. If GetDiagnosticsAsync reverts to sequential
        // awaits, the first lane blocks forever and this test fails on timeout.
        var barrier = new AsyncBarrier(4);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var identityStore = new FakeIdentityDiagnosticsStore
        {
            CanConnectHandler = async ct =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return true;
            }
        };

        SigningCredentials signingCredentials = CreateTestSigningCredentials();
        var keyMaterialService = new FakeKeyMaterialService
        {
            GetSigningCredentialsHandler = async ct =>
            {
                await barrier.SignalAndWaitAsync(ct);
                return signingCredentials;
            },
            GetValidationKeysHandler = _ => Task.FromResult<IReadOnlyCollection<SecurityKeyInfo>>(
                [new SecurityKeyInfo { Key = signingCredentials.Key, SigningAlgorithm = signingCredentials.Algorithm }])
        };

        await using ConfigurationDbContext configDb = CreateConfigurationDbContext(async ct =>
        {
            await barrier.SignalAndWaitAsync(ct);
            return true;
        });
        await using PersistedGrantDbContext operationalDb = CreatePersistedGrantDbContext(async ct =>
        {
            await barrier.SignalAndWaitAsync(ct);
            return true;
        });

        var service = new DiagnosticsService(
            identityStore,
            configDb,
            operationalDb,
            keyMaterialService,
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        DiagnosticsModel result = await service.GetDiagnosticsAsync(cts.Token);

        Assert.Equal(3, result.StoreHealth.Count);
        Assert.All(result.StoreHealth, s => Assert.True(s.IsHealthy));
        Assert.Equal("test-kid", result.SigningKeyId);
        Assert.Single(result.ActiveValidationKeys);
    }

    [Fact]
    public async Task Should_PreserveFixedStoreHealthOrderRegardlessOfCompletionOrder_When_GetDiagnostics()
    {
        var releaseIdentity = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseConfiguration = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var identityFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var identityStore = new FakeIdentityDiagnosticsStore
        {
            CanConnectHandler = async ct =>
            {
                await releaseIdentity.Task.WaitAsync(ct);
                identityFinished.SetResult();
                return true;
            }
        };

        var keyMaterialService = new FakeKeyMaterialService();

        await using ConfigurationDbContext configDb = CreateConfigurationDbContext(async ct =>
        {
            await releaseConfiguration.Task.WaitAsync(ct);
            return true;
        });
        await using PersistedGrantDbContext operationalDb = CreatePersistedGrantDbContext(_ => Task.FromResult(true));

        var service = new DiagnosticsService(
            identityStore,
            configDb,
            operationalDb,
            keyMaterialService,
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        var pending = service.GetDiagnosticsAsync();
        Assert.False(pending.IsCompleted);
        releaseIdentity.SetResult(true);
        await identityFinished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(pending.IsCompleted);
        releaseConfiguration.SetResult(true);
        DiagnosticsModel result = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(
            ["Identity Store", "Configuration Store", "Operational Store"],
            result.StoreHealth.Select(s => s.Name).ToArray());
    }

    [Fact]
    public async Task Should_ExecuteIdentityStoreAndKeyMaterialCallsStrictlySequentiallyWithinEachLane_When_GetDiagnostics()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expectedHolder = new ReservedClaimHolder
        {
            UserId = UserId.Create("user-1"),
            UserName = "alice",
            ClaimType = "role",
            ClaimValue = "SysAdmin"
        };

        var identityStore = new FakeIdentityDiagnosticsStore
        {
            CanConnectHandler = async ct =>
            {
                await release.Task.WaitAsync(ct);
                return true;
            },
            GetDistinctClaimTypesHandler = async ct =>
            {
                await release.Task.WaitAsync(ct);
                return ["role", "department"];
            },
            GetClaimHoldersHandler = async (claimTypes, ct) =>
            {
                await release.Task.WaitAsync(ct);
                Assert.Equal(["role"], claimTypes.ToArray());
                return [expectedHolder];
            }
        };

        SigningCredentials signingCredentials = CreateTestSigningCredentials("seq-kid");
        var keyMaterialService = new FakeKeyMaterialService
        {
            GetSigningCredentialsHandler = async ct =>
            {
                await release.Task.WaitAsync(ct);
                return signingCredentials;
            },
            GetValidationKeysHandler = async ct =>
            {
                await release.Task.WaitAsync(ct);
                return new[] { new SecurityKeyInfo { Key = signingCredentials.Key, SigningAlgorithm = signingCredentials.Algorithm } };
            }
        };

        await using ConfigurationDbContext configDb = CreateConfigurationDbContext();
        await using PersistedGrantDbContext operationalDb = CreatePersistedGrantDbContext();

        var service = new DiagnosticsService(
            identityStore,
            configDb,
            operationalDb,
            keyMaterialService,
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        var pending = service.GetDiagnosticsAsync();
        Assert.Equal([nameof(IIdentityDiagnosticsStore.CanConnectAsync)], identityStore.CallLog);
        Assert.Equal([nameof(IKeyMaterialService.GetSigningCredentialsAsync)], keyMaterialService.CallLog);
        release.SetResult();
        DiagnosticsModel result = await pending.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(
            [
                nameof(IIdentityDiagnosticsStore.CanConnectAsync),
                nameof(IIdentityDiagnosticsStore.GetDistinctUserClaimTypesAsync),
                nameof(IIdentityDiagnosticsStore.GetClaimHoldersAsync)
            ],
            identityStore.CallLog);

        Assert.Equal(
            [
                nameof(IKeyMaterialService.GetSigningCredentialsAsync),
                nameof(IKeyMaterialService.GetValidationKeysAsync)
            ],
            keyMaterialService.CallLog);

        Assert.Single(result.ReservedClaimHolders);
        Assert.Equal("alice", result.ReservedClaimHolders[0].UserName);
        Assert.Equal("seq-kid", result.SigningKeyId);
        Assert.Single(result.ActiveValidationKeys);
    }

    [Fact]
    public async Task Should_BeIsolatedPerCheck_When_GetDiagnosticsWithStoreOrKeyFailures()
    {
        var identityStore = new FakeIdentityDiagnosticsStore
        {
            CanConnectHandler = _ => Task.FromResult(true),
            GetDistinctClaimTypesHandler = _ => throw new InvalidOperationException("Claims query failed")
        };

        SigningCredentials signingCredentials = CreateTestSigningCredentials("healthy-kid");
        var keyMaterialService = new FakeKeyMaterialService
        {
            GetSigningCredentialsHandler = _ => throw new InvalidOperationException("Signing key load failed"),
            GetValidationKeysHandler = _ => Task.FromResult<IReadOnlyCollection<SecurityKeyInfo>>(
                [new SecurityKeyInfo { Key = signingCredentials.Key, SigningAlgorithm = signingCredentials.Algorithm }])
        };

        await using ConfigurationDbContext configDb = CreateConfigurationDbContext(_ => Task.FromResult(false));
        await using PersistedGrantDbContext operationalDb = CreatePersistedGrantDbContext(_ => Task.FromResult(true));

        var service = new DiagnosticsService(
            identityStore,
            configDb,
            operationalDb,
            keyMaterialService,
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        DiagnosticsModel result = await service.GetDiagnosticsAsync();

        Assert.Equal(3, result.StoreHealth.Count);
        Assert.Equal("Identity Store", result.StoreHealth[0].Name);
        Assert.True(result.StoreHealth[0].IsHealthy);
        Assert.Equal("Connected", result.StoreHealth[0].Detail);

        Assert.Equal("Configuration Store", result.StoreHealth[1].Name);
        Assert.False(result.StoreHealth[1].IsHealthy);
        Assert.Equal("Unable to connect to the store.", result.StoreHealth[1].Detail);

        Assert.Equal("Operational Store", result.StoreHealth[2].Name);
        Assert.True(result.StoreHealth[2].IsHealthy);
        Assert.Equal("Connected", result.StoreHealth[2].Detail);

        Assert.Equal("(error)", result.SigningKeyId);
        Assert.Equal("(error)", result.SigningAlgorithm);
        Assert.Single(result.ActiveValidationKeys);
        Assert.Equal("healthy-kid", result.ActiveValidationKeys[0].KeyId);
        Assert.Empty(result.ReservedClaimHolders);
    }

    [Fact]
    public async Task Should_BeIsolated_When_GetDiagnosticsWithIdentityStoreExceptionAndValidationKeysException()
    {
        var identityStore = new FakeIdentityDiagnosticsStore
        {
            CanConnectHandler = _ => throw new InvalidOperationException("Identity store threw")
        };

        SigningCredentials signingCredentials = CreateTestSigningCredentials("valid-signing-kid");
        var keyMaterialService = new FakeKeyMaterialService
        {
            GetSigningCredentialsHandler = _ => Task.FromResult<SigningCredentials?>(signingCredentials),
            GetValidationKeysHandler = _ => throw new InvalidOperationException("Validation keys failed")
        };

        await using ConfigurationDbContext configDb = CreateConfigurationDbContext();
        await using PersistedGrantDbContext operationalDb = CreatePersistedGrantDbContext();

        var service = new DiagnosticsService(
            identityStore,
            configDb,
            operationalDb,
            keyMaterialService,
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        DiagnosticsModel result = await service.GetDiagnosticsAsync();

        Assert.Equal("Identity Store", result.StoreHealth[0].Name);
        Assert.False(result.StoreHealth[0].IsHealthy);
        Assert.Equal("An error occurred while checking store health.", result.StoreHealth[0].Detail);

        Assert.True(result.StoreHealth[1].IsHealthy);
        Assert.True(result.StoreHealth[2].IsHealthy);

        Assert.Equal("valid-signing-kid", result.SigningKeyId);
        Assert.Equal(SecurityAlgorithms.HmacSha256, result.SigningAlgorithm);
        Assert.Empty(result.ActiveValidationKeys);
    }

    private sealed class AsyncBarrier(int participantCount)
    {
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _remaining = participantCount;

        public Task SignalAndWaitAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Decrement(ref _remaining) == 0)
                _allArrived.TrySetResult();

            return _allArrived.Task.WaitAsync(cancellationToken);
        }
    }

    private sealed class CallbackDatabaseFacade(
        DbContext context,
        Func<CancellationToken, Task<bool>> canConnectHandler) : DatabaseFacade(context)
    {
        private readonly Func<CancellationToken, Task<bool>> _canConnectHandler = canConnectHandler;

        public override Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) =>
            _canConnectHandler(cancellationToken);
    }

    private sealed class TestConfigurationDbContext(
        DbContextOptions<ConfigurationDbContext> options,
        Func<CancellationToken, Task<bool>>? canConnectHandler) : ConfigurationDbContext(options)
    {
        private readonly Func<CancellationToken, Task<bool>>? _canConnectHandler = canConnectHandler;

        public override DatabaseFacade Database =>
            _canConnectHandler is null ? base.Database : new CallbackDatabaseFacade(this, _canConnectHandler);
    }

    private sealed class TestPersistedGrantDbContext(
        DbContextOptions<PersistedGrantDbContext> options,
        Func<CancellationToken, Task<bool>>? canConnectHandler) : PersistedGrantDbContext(options)
    {
        private readonly Func<CancellationToken, Task<bool>>? _canConnectHandler = canConnectHandler;

        public override DatabaseFacade Database =>
            _canConnectHandler is null ? base.Database : new CallbackDatabaseFacade(this, _canConnectHandler);
    }

    private sealed class FakeIdentityDiagnosticsStore : IIdentityDiagnosticsStore
    {
        private int _activeCalls;
        public List<string> CallLog { get; } = [];

        public Func<CancellationToken, Task<bool>> CanConnectHandler { get; init; } =
            _ => Task.FromResult(true);

        public Func<CancellationToken, Task<IReadOnlyList<string>>> GetDistinctClaimTypesHandler { get; init; } =
            _ => Task.FromResult<IReadOnlyList<string>>([]);

        public Func<IReadOnlyCollection<string>, CancellationToken, Task<IReadOnlyList<ReservedClaimHolder>>>
            GetClaimHoldersHandler { get; init; } =
            (_, _) => Task.FromResult<IReadOnlyList<ReservedClaimHolder>>([]);

        public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(CanConnectAsync), () => CanConnectHandler(cancellationToken));

        public Task<IReadOnlyList<string>> GetDistinctUserClaimTypesAsync(CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(GetDistinctUserClaimTypesAsync), () => GetDistinctClaimTypesHandler(cancellationToken));

        public Task<int> CountClaimHoldersAsync(
            IReadOnlyCollection<string> claimTypes,
            CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(CountClaimHoldersAsync), async () =>
                (await GetClaimHoldersHandler(claimTypes, cancellationToken)).Count);

        public Task<ClaimHoldersPage> GetClaimHoldersAsync(
            IReadOnlyCollection<string> claimTypes,
            int maxRows = IIdentityDiagnosticsStore.DefaultMaxClaimHolders,
            CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(GetClaimHoldersAsync), async () =>
            {
                IReadOnlyList<ReservedClaimHolder> holders = await GetClaimHoldersHandler(claimTypes, cancellationToken);
                return new ClaimHoldersPage(holders.Take(maxRows).ToList(), holders.Count);
            });

        private async Task<T> RunExclusiveAsync<T>(string methodName, Func<Task<T>> action)
        {
            if (Interlocked.Increment(ref _activeCalls) != 1)
                throw new InvalidOperationException(
                    $"Concurrent operation detected on {nameof(IIdentityDiagnosticsStore)} during {methodName}.");

            try
            {
                CallLog.Add(methodName);
                return await action();
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
            }
        }
    }

    private sealed class FakeKeyMaterialService : IKeyMaterialService
    {
        private int _activeCalls;
        public List<string> CallLog { get; } = [];

        public Func<CancellationToken, Task<SigningCredentials?>> GetSigningCredentialsHandler { get; init; } =
            _ => Task.FromResult<SigningCredentials?>(null);

        public Func<CancellationToken, Task<IReadOnlyCollection<SecurityKeyInfo>>> GetValidationKeysHandler { get; init; } =
            _ => Task.FromResult<IReadOnlyCollection<SecurityKeyInfo>>([]);

        public Task<IReadOnlyCollection<SigningCredentials>> GetAllSigningCredentialsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyCollection<SigningCredentials>>([]);

        public Task<SigningCredentials> GetSigningCredentialsAsync(
            IEnumerable<string>? allowedAlgorithms = null,
            CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(GetSigningCredentialsAsync), () => GetSigningCredentialsHandler(cancellationToken))!;

        public Task<IReadOnlyCollection<SecurityKeyInfo>> GetValidationKeysAsync(
            CancellationToken cancellationToken = default) =>
            RunExclusiveAsync(nameof(GetValidationKeysAsync), () => GetValidationKeysHandler(cancellationToken));

        private async Task<T> RunExclusiveAsync<T>(string methodName, Func<Task<T>> action)
        {
            if (Interlocked.Increment(ref _activeCalls) != 1)
                throw new InvalidOperationException(
                    $"Concurrent operation detected on {nameof(IKeyMaterialService)} during {methodName}.");

            try
            {
                CallLog.Add(methodName);
                return await action();
            }
            finally
            {
                Interlocked.Decrement(ref _activeCalls);
            }
        }
    }

    [Fact]
    public async Task Should_CountReservedClaimsWithoutFetchingHolderRows_When_GetDashboardDiagnostics()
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

        await using var config = CreateConfigurationDbContext();
        await using var grants = CreatePersistedGrantDbContext();
        var service = new DiagnosticsService(
            identityStore.Object,
            config,
            grants,
            new FakeKeyMaterialService(),
            CreateReservedClaimPolicy(),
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
    }

    [Fact]
    public async Task Should_ReportTruncatedHolders_When_StoreReturnsTruncatedPage()
    {
        var holders = new List<ReservedClaimHolder>
        {
            new()
            {
                UserId = UserId.Create("user-1"),
                UserName = "alice",
                ClaimType = "ROLE",
                ClaimValue = "SysAdmin"
            },
            new()
            {
                UserId = UserId.Create("user-2"),
                UserName = "bob",
                ClaimType = "ROLE",
                ClaimValue = "SysAdmin"
            }
        };

        var identityStore = new Mock<IIdentityDiagnosticsStore>();
        identityStore.Setup(s => s.CanConnectAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        identityStore.Setup(s => s.GetDistinctUserClaimTypesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { "dept", "ROLE" });
        identityStore.Setup(s => s.GetClaimHoldersAsync(
                It.Is<IReadOnlyCollection<string>>(types => types.Count == 1 && types.Contains("ROLE")),
                IIdentityDiagnosticsStore.DefaultMaxClaimHolders,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ClaimHoldersPage(holders, TotalCount: 5));

        await using var config = CreateConfigurationDbContext();
        await using var grants = CreatePersistedGrantDbContext();
        var service = new DiagnosticsService(
            identityStore.Object,
            config,
            grants,
            new FakeKeyMaterialService(),
            CreateReservedClaimPolicy(),
            NullLogger<DiagnosticsService>.Instance);

        DiagnosticsModel result = await service.GetDiagnosticsAsync();

        Assert.Equal(2, result.ReservedClaimHolders.Count);
        Assert.Equal(5, result.TotalReservedClaimHolders);
        Assert.True(result.ReservedClaimHoldersTruncated);
    }
}
