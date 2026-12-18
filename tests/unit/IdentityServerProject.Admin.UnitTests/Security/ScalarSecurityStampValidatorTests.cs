using System.Data.Common;
using System.Security.Claims;
using IdentityServerProject.Data;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Security;

public sealed class ScalarSecurityStampValidatorTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly RecordingReadInterceptor _interceptor = new();
    private readonly ApplicationDbContext _dbContext;
    private readonly Mock<SignInManager<ApplicationUser>> _signInManager;
    private readonly IdentityOptions _identityOptions = new();
    private readonly FakeTimeProvider _timeProvider = new(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));

    public ScalarSecurityStampValidatorTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_interceptor)
            .Options;

        _dbContext = new ApplicationDbContext(options);
        _dbContext.Database.EnsureCreated();

        var userStore = new Mock<IUserStore<ApplicationUser>>();
        var userManager = new Mock<UserManager<ApplicationUser>>(
            userStore.Object, null!, null!, null!, null!, null!, null!, null!, null!);
        var contextAccessor = new Mock<IHttpContextAccessor>();
        var claimsFactory = new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>();
        var identityOptions = Options.Create(_identityOptions);
        var logger = new Mock<ILogger<SignInManager<ApplicationUser>>>();
        var schemes = new Mock<IAuthenticationSchemeProvider>();
        var confirmation = new Mock<IUserConfirmation<ApplicationUser>>();

        _signInManager = new Mock<SignInManager<ApplicationUser>>(
            userManager.Object,
            contextAccessor.Object,
            claimsFactory.Object,
            identityOptions,
            logger.Object,
            schemes.Object,
            confirmation.Object);
        _signInManager.Setup(m => m.SignOutAsync()).Returns(Task.CompletedTask);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task ValidateAsync_MatchingStamp_LeavesPrincipalUnchanged_DoesNotRenew_AndRunsSingleScalarQuery()
    {
        await SeedUserAsync("user-1", "stamp-abc");
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-1", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal, _timeProvider.GetUtcNow());
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Same(principal, context.Principal);
        Assert.False(context.ShouldRenew);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Never);

        Assert.Single(_interceptor.Commands);
        string sql = _interceptor.Commands[0];
        Assert.Contains("SecurityStamp", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PasswordHash", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AspNetUserRoles", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AspNetUserClaims", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidateAsync_MismatchedStamp_RejectsPrincipalAndSignsOut()
    {
        await SeedUserAsync("user-1", "stamp-new");
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        Assert.False(context.ShouldRenew);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task ValidateAsync_DeletedUser_RejectsPrincipalAndSignsOut()
    {
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("missing-user", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task ValidateAsync_NullStoredStamp_RejectsPrincipalAndSignsOut()
    {
        await SeedUserAsync("user-null-stamp", null);
        _interceptor.Reset();

        ClaimsPrincipal principal = CreatePrincipal("user-null-stamp", "stamp-abc");
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Single(_interceptor.Commands);
    }

    [Fact]
    public async Task ValidateAsync_MissingUserIdClaim_FailsClosedWithoutQueryingDatabase()
    {
        _interceptor.Reset();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.SecurityStampClaimType, "stamp-abc")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Empty(_interceptor.Commands);
    }

    [Fact]
    public async Task ValidateAsync_MissingSecurityStampClaim_FailsClosedWithoutQueryingDatabase()
    {
        _interceptor.Reset();

        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.UserIdClaimType, "user-1")
        ], IdentityConstants.ApplicationScheme));
        CookieValidatePrincipalContext context = CreateContext(principal);
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.Zero);

        await validator.ValidateAsync(context);

        Assert.Null(context.Principal);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
        Assert.Empty(_interceptor.Commands);
    }

    [Fact]
    public async Task ValidateAsync_NonZeroValidationInterval_SkipsWithinIntervalAndValidatesAfterInterval()
    {
        await SeedUserAsync("user-1", "stamp-new");
        _interceptor.Reset();

        DateTimeOffset issuedUtc = _timeProvider.GetUtcNow();
        ScalarSecurityStampValidator validator = CreateValidator(TimeSpan.FromMinutes(5));

        // Within interval: skips DB query and leaves principal untouched.
        _timeProvider.Advance(TimeSpan.FromMinutes(4));
        ClaimsPrincipal withinPrincipal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext withinContext = CreateContext(withinPrincipal, issuedUtc);
        await validator.ValidateAsync(withinContext);

        Assert.Same(withinPrincipal, withinContext.Principal);
        Assert.Empty(_interceptor.Commands);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Never);

        // Past interval: runs scalar query and rejects mismatched stamp.
        _timeProvider.Advance(TimeSpan.FromMinutes(2));
        ClaimsPrincipal afterPrincipal = CreatePrincipal("user-1", "stamp-old");
        CookieValidatePrincipalContext afterContext = CreateContext(afterPrincipal, issuedUtc);
        await validator.ValidateAsync(afterContext);

        Assert.Null(afterContext.Principal);
        Assert.Single(_interceptor.Commands);
        _signInManager.Verify(m => m.SignOutAsync(), Times.Once);
    }

    private ScalarSecurityStampValidator CreateValidator(TimeSpan validationInterval) => new(
        _dbContext,
        _signInManager.Object,
        Options.Create(_identityOptions),
        Options.Create(new SecurityStampValidatorOptions { ValidationInterval = validationInterval }),
        _timeProvider);

    private ClaimsPrincipal CreatePrincipal(string userId, string securityStamp) => new(
        new ClaimsIdentity(
        [
            new Claim(_identityOptions.ClaimsIdentity.UserIdClaimType, userId),
            new Claim(_identityOptions.ClaimsIdentity.SecurityStampClaimType, securityStamp)
        ], IdentityConstants.ApplicationScheme));

    private static CookieValidatePrincipalContext CreateContext(
        ClaimsPrincipal principal,
        DateTimeOffset? issuedUtc = null)
    {
        var properties = new AuthenticationProperties { IssuedUtc = issuedUtc };
        var ticket = new AuthenticationTicket(principal, properties, IdentityConstants.ApplicationScheme);
        var scheme = new AuthenticationScheme(
            IdentityConstants.ApplicationScheme,
            IdentityConstants.ApplicationScheme,
            typeof(CookieAuthenticationHandler));

        return new CookieValidatePrincipalContext(
            new DefaultHttpContext(),
            scheme,
            new CookieAuthenticationOptions(),
            ticket);
    }

    private async Task SeedUserAsync(string id, string? securityStamp)
    {
        _dbContext.Users.Add(new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@sales.local",
            NormalizedUserName = $"{id}@SALES.LOCAL".ToUpperInvariant(),
            Email = $"{id}@sales.local",
            NormalizedEmail = $"{id}@SALES.LOCAL".ToUpperInvariant(),
            SecurityStamp = securityStamp
        });
        await _dbContext.SaveChangesAsync();
        _dbContext.ChangeTracker.Clear();
    }

    private sealed class RecordingReadInterceptor : DbCommandInterceptor
    {
        public List<string> Commands { get; } = [];

        public void Reset() => Commands.Clear();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Record(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return ValueTask.FromResult(result);
        }

        private void Record(DbCommand command)
        {
            if (command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            {
                Commands.Add(command.CommandText);
            }
        }
    }
}
