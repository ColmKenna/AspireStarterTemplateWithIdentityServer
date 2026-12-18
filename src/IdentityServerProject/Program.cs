using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Security;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Diagnostics;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.AddSqlServerDbContext<ApplicationDbContext>("IdentityDb");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();

IDataProtectionBuilder dataProtection = builder.Services
    .AddDataProtection()
    .SetApplicationName("IdentityServerProject")
    .PersistKeysToDbContext<ApplicationDbContext>();

if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    string? certificatePath = builder.Configuration["DataProtection:CertificatePath"];
    string? certificatePassword = builder.Configuration["DataProtection:CertificatePassword"];
    if (string.IsNullOrWhiteSpace(certificatePath) || string.IsNullOrWhiteSpace(certificatePassword))
        throw new InvalidOperationException(
            "DataProtection:CertificatePath and DataProtection:CertificatePassword are required outside Development.");

    string resolvedCertificatePath = Path.IsPathRooted(certificatePath)
        ? certificatePath
        : Path.Combine(builder.Environment.ContentRootPath, certificatePath);
    try
    {
        X509Certificate2 certificate = Pkcs12CertificateLoader.LoadFromFile(
            resolvedCertificatePath,
            certificatePassword);
        dataProtection.ProtectKeysWithCertificate(certificate);
    }
    catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
    {
        throw new InvalidOperationException(
            "The configured Data Protection certificate could not be loaded.", ex);
    }
}

builder.Services.AddOptions<AdminConsoleOptions>()
    .Bind(builder.Configuration.GetSection("AdminConsole"))
    .Validate(
        options => options.DefaultPageSize is >= AdminConsoleOptions.MinPageSize and <= AdminConsoleOptions.MaxPageSize,
        $"AdminConsole:DefaultPageSize must be between {AdminConsoleOptions.MinPageSize} and {AdminConsoleOptions.MaxPageSize}.")
    .ValidateOnStart();

builder.Services.AddOptions<IdentityServerCachingOptions>()
    .Bind(builder.Configuration.GetSection(IdentityServerCachingOptions.SectionName))
    .Validate(
        options => options.IsValid,
        "IdentityServer:Caching expiration settings must all be greater than zero seconds.")
    .ValidateOnStart();

IdentityServerCachingOptions cachingOptions = builder.Configuration
    .GetSection(IdentityServerCachingOptions.SectionName)
    .Get<IdentityServerCachingOptions>() ?? new IdentityServerCachingOptions();

builder.Services.AddOptions<BackChannelLogoutOptions>()
    .Bind(builder.Configuration.GetSection(BackChannelLogoutOptions.SectionName))
    .Validate(
        options => options.IsValid,
        $"IdentityServer:BackChannelLogout:TimeoutSeconds must be between {BackChannelLogoutOptions.MinTimeoutSeconds} and {BackChannelLogoutOptions.MaxTimeoutSeconds}.")
    .ValidateOnStart();

BackChannelLogoutOptions backChannelLogoutOptions = builder.Configuration
    .GetSection(BackChannelLogoutOptions.SectionName)
    .Get<BackChannelLogoutOptions>() ?? new BackChannelLogoutOptions();

bool isDevelopmentOrTesting =
    builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");
BackChannelLogoutPolicy backChannelLogoutPolicy =
    BackChannelLogoutPolicy.Create(isDevelopmentOrTesting, backChannelLogoutOptions);
builder.Services.AddSingleton(backChannelLogoutPolicy);

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 8;
        options.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// Admin mutations rotate the Identity security stamp and evict the cached stamp
// immediately after commit. Validate on every authenticated request via the
// short-TTL in-memory cache backed by a single scalar lookup so steady-state
// requests avoid IdentityDb reads while revoked cookies still fail immediately.
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<MemorySecurityStampCache>();
builder.Services.AddSingleton<ISecurityStampCache>(sp => sp.GetRequiredService<MemorySecurityStampCache>());
builder.Services.AddSingleton<ISecurityStampCacheInvalidator>(sp => sp.GetRequiredService<MemorySecurityStampCache>());
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.Zero);
builder.Services.Replace(ServiceDescriptor.Scoped<ISecurityStampValidator, ScalarSecurityStampValidator>());

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";

    // Stated rather than inherited. HttpOnly and Lax are already the framework defaults;
    // writing them down is the point, because a consumer reading this file should see the
    // decisions rather than have to know what ASP.NET Core picks when nobody chooses.
    options.Cookie.HttpOnly = true;

    // SameSite is deliberately not set here. IdentityServer's ASP.NET Identity integration
    // post-configures this cookie to SameSiteMode.None, after this callback runs, so that it
    // survives the cross-site contexts the protocol needs — front-channel logout iframes and
    // the check-session endpoint. Setting it here would be overwritten and would leave this
    // file claiming a value the application does not use.
    //
    // That makes Secure non-negotiable rather than merely advisable: browsers reject
    // SameSite=None unless the cookie is also Secure, and the previous default of
    // SameAsRequest would have emitted exactly that combination over plain HTTP.
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;

    // The framework defaults, made visible. A template cannot know a consumer's risk
    // appetite; it can make sure they are looking at a knob rather than an absence.
    // Revocation does not wait for these — SecurityStampValidator above runs every request.
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
});

string? configuredIssuerUri = builder.Configuration[HostSecurityConfiguration.IssuerUriKey];
string? issuerUri = HostSecurityConfiguration.ValidateIssuerUri(configuredIssuerUri, requireHttps: false);

IIdentityServerBuilder isBuilder = builder.Services
    .AddIdentityServer(options =>
    {
        if (issuerUri is not null)
            options.IssuerUri = issuerUri;

        options.EmitStaticAudienceClaim = true;
        options.Events.RaiseSuccessEvents = true;
        options.Events.RaiseFailureEvents = true;
        options.Events.RaiseInformationEvents = true;

        // Stated explicitly from IdentityServer:Caching rather than inherited from Duende's
        // SDK defaults. Admin mutations evict affected entries immediately after commit; these
        // TTLs bound staleness for out-of-band database updates.
        options.Caching.ClientStoreExpiration = TimeSpan.FromSeconds(cachingOptions.ClientStoreExpirationSeconds);
        options.Caching.ResourceStoreExpiration = TimeSpan.FromSeconds(cachingOptions.ResourceStoreExpirationSeconds);
        options.Caching.CorsExpiration = TimeSpan.FromSeconds(cachingOptions.CorsExpirationSeconds);
    })
    .AddAspNetIdentity<ApplicationUser>()
    .AddConfigurationStore(options =>
    {
        options.ConfigureDbContext = db => db.UseSqlServer(
            builder.Configuration.GetConnectionString("IdentityConfigDb") ??
            "Server=(localdb)\\mssqllocaldb;Database=IdentityConfigDb_DesignTime;Trusted_Connection=True;MultipleActiveResultSets=true",
            sql => sql
                .MigrationsAssembly(typeof(Program).Assembly.FullName)
                .EnableRetryOnFailure());
    })
    .AddConfigurationStoreCache()
    .AddOperationalStore(options =>
    {
        options.ConfigureDbContext = db => db.UseSqlServer(
            builder.Configuration.GetConnectionString("IdentityOperationalDb") ??
            "Server=(localdb)\\mssqllocaldb;Database=IdentityOperationalDb_DesignTime;Trusted_Connection=True;MultipleActiveResultSets=true",
            sql => sql
                .MigrationsAssembly(typeof(Program).Assembly.FullName)
                .EnableRetryOnFailure());

        // Off by default, which means expired authorisation codes, refresh tokens and
        // reference tokens accumulate in PersistedGrants forever. The symptom arrives
        // months later as slow token operations, and the cause is a one-line opt-in.
        options.EnableTokenCleanup = true;
        options.TokenCleanupInterval = 3600; // seconds; stated rather than inherited

        // RemoveConsumedTokens is deliberately left off: it discards refresh tokens once
        // used, which also discards the evidence reuse detection relies on. That is a
        // consumer's call, not a default worth propagating.
    });

isBuilder
    .AddBackChannelLogoutHttpClient(client =>
    {
        client.Timeout = backChannelLogoutPolicy.RequestTimeout;
    })
    .AddHttpMessageHandler(sp =>
        new BackChannelLogoutRequestValidationHandler(sp.GetRequiredService<BackChannelLogoutPolicy>()))
    .ConfigurePrimaryHttpMessageHandler(sp =>
        BackChannelLogoutHttpClientHandlerFactory.CreateSocketsHttpHandler(
            sp.GetRequiredService<BackChannelLogoutPolicy>()));

if (isDevelopmentOrTesting)
    isBuilder.AddDeveloperSigningCredential(false);
else
{
    string? certPath = builder.Configuration["IdentityServer:SigningCertificatePath"];
    string? certPassword = builder.Configuration["IdentityServer:SigningCertificatePassword"];
    if (string.IsNullOrWhiteSpace(certPath) || string.IsNullOrWhiteSpace(certPassword))
        throw new InvalidOperationException(
            "IdentityServer:SigningCertificatePath and IdentityServer:SigningCertificatePassword are required outside Development.");

    string resolvedCertPath = Path.IsPathRooted(certPath)
        ? certPath
        : Path.Combine(builder.Environment.ContentRootPath, certPath);
    X509Certificate2 cert = Pkcs12CertificateLoader.LoadFromFile(resolvedCertPath, certPassword);
    isBuilder.AddSigningCredential(cert);

    HostSecurityConfiguration.ValidateAllowedHosts(builder.Configuration[HostSecurityConfiguration.AllowedHostsKey]);
    HostSecurityConfiguration.ValidateIssuerUri(configuredIssuerUri, requireHttps: true);
}

builder.Services.AddHealthChecks()
    .AddDbContextCheck<ConfigurationDbContext>("ConfigurationDb")
    .AddDbContextCheck<PersistedGrantDbContext>("OperationalDb");

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("SysAdminOnly", policy => policy.RequireRole(Config.SysAdminRole));

    // Protection by omission. An endpoint that declares no authorisation is denied rather
    // than served, so a page added outside the /Admin convention fails closed. Everything
    // meant to be reachable anonymously says so: the [AllowAnonymous] pages under /Account
    // and /Error, the root redirect below, and the health endpoints in ServiceDefaults.
    // Duende's protocol endpoints are unaffected — UseIdentityServer runs before
    // UseAuthorization and terminates those requests first.
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

builder.Services.AddRazorPages(options => { options.Conventions.AuthorizeFolder("/Admin", "SysAdminOnly"); });

builder.Services.AddIdentityServerAdminServices();

// Host-owned adapters for the persistence ports the admin-services library defines. The library
// stays free of any reference to ApplicationDbContext/ApplicationUser; these are the only classes
// that bridge the two.
builder.Services.AddScoped<IIdentityUserAdministrationStore, EfIdentityUserAdministrationStore>();
builder.Services.AddScoped<IRoleAdministrationStore, EfRoleAdministrationStore>();
builder.Services.AddScoped<IAdminAuditStore, EfAdminAuditStore>();
builder.Services.AddScoped<ISecretRevealStore, EfSecretRevealStore>();
builder.Services.AddScoped<IIdentityDiagnosticsStore, EfIdentityDiagnosticsStore>();
builder.Services.AddSingleton<IConfigurationStoreCacheInvalidator, DuendeConfigurationStoreCacheInvalidator>();

builder.Services.AddScoped<IDatabaseSchemaReadinessValidator, DatabaseSchemaReadinessValidator>();

WebApplication app = builder.Build();

if (args.Contains("--bootstrap-admin"))
{
    await AdminBootstrapper.BootstrapSysAdminAsync(app.Services, app.Configuration);
    return;
}

await using (AsyncServiceScope migrationScope = app.Services.CreateAsyncScope())
{
    // Runs first and only in Development, so a fresh clone reaches a running host with a
    // single `dotnet run --project AppHost` rather than a manual migration-bundle step. The
    // readiness check right after this would otherwise fail closed on that same empty schema.
    await DevelopmentSeeder.ApplyDevelopmentMigrationsAsync(
        app.Environment,
        migrationScope.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
        migrationScope.ServiceProvider.GetRequiredService<ConfigurationDbContext>(),
        migrationScope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>());
}

await using (AsyncServiceScope scope = app.Services.CreateAsyncScope())
{
    // Deployment applies reviewed migration bundles. The web process only verifies
    // readiness and must do so before any environment-specific seed operation. In
    // Development the migrations just above make this a no-op; it still runs there so
    // Development exercises the same gate Production relies on.
    await scope.ServiceProvider
        .GetRequiredService<IDatabaseSchemaReadinessValidator>()
        .EnsureReadyAsync();
}

await DevelopmentSeeder.SeedIfDevelopmentAsync(app.Environment, async () =>
{
    using IServiceScope scope = app.Services.CreateScope();
    IServiceProvider services = scope.ServiceProvider;

    ConfigurationDbContext configDb = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();

    UserManager<ApplicationUser> userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
    RoleManager<IdentityRole> roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

    // All seed credentials are development-only values now that runtime admin bootstrapping
    // is decoupled into --bootstrap-admin. They are demanded when this seed runs, not on every start.
    string sysAdminEmail = app.Configuration.Required("Seed:SysAdminEmail");
    string sysAdminPassword = app.Configuration.Required("Seed:SysAdminPassword");
    string testUserPassword = app.Configuration.Required("Seed:TestUserPassword");

    var seedClients = new List<SeedClientSpec>();

    void TryAddSeedClient(string clientId, string displayName, string uriKey, string secretKey)
    {
        string? uri = app.Configuration[uriKey];
        string? secret = app.Configuration[secretKey];
        if (!string.IsNullOrWhiteSpace(uri) && !string.IsNullOrWhiteSpace(secret))
            seedClients.Add(new SeedClientSpec(clientId, displayName, AbsoluteHttpUri.Create(uri), secret));
    }

    TryAddSeedClient("sales-web", "Sales Razor Web App", "Clients:SalesWebClientUri", "Clients:SalesWebSecret");
    TryAddSeedClient("sales-spa-bff", "Sales SPA (BFF)", "Clients:SpaBffClientUri", "Clients:SpaBffSecret");
    TryAddSeedClient("razorclient", "Example Razor Client", "Clients:RazorClientUri", "Clients:RazorSecret");
    TryAddSeedClient("blazorclient", "Example Blazor Client", "Clients:BlazorClientUri", "Clients:BlazorSecret");

    if (seedClients.Count == 0)
        throw new InvalidOperationException(
            "At least one development client URI and secret must be configured under 'Clients:*'.");

    // Duende's own Client defaults are these same three values, so leaving the section unset
    // in configuration changes nothing observable — it exists as a documented, effective knob
    // for a consumer who wants shorter-lived tokens, not as a mandatory setting.
    var tokenLifetimes = new TokenLifetimes(
        app.Configuration.GetValue(
            "IdentityServer:TokenLifetimes:AccessTokenLifetimeSeconds",
            TokenLifetimes.Default.AccessTokenLifetimeSeconds),
        app.Configuration.GetValue(
            "IdentityServer:TokenLifetimes:IdentityTokenLifetimeSeconds",
            TokenLifetimes.Default.IdentityTokenLifetimeSeconds),
        app.Configuration.GetValue(
            "IdentityServer:TokenLifetimes:AuthorizationCodeLifetimeSeconds",
            TokenLifetimes.Default.AuthorizationCodeLifetimeSeconds));

    await SeedData.SeedAsync(
        configDb,
        userManager,
        roleManager,
        seedClients,
        sysAdminEmail,
        sysAdminPassword,
        testUserPassword,
        tokenLifetimes);
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseStatusCodePagesWithReExecute("/Error");
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "SAMEORIGIN");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    await next();
});

app.UseHttpsRedirection();
app.UseStaticFiles();

app.UseRouting();
app.UseAuthentication();
app.UseIdentityServer();
app.UseAuthorization();

// Anonymous on purpose: challenging here would hand the login page returnUrl=/ when the
// console is where the user is actually going. The challenge happens at /Admin instead.
app.MapGet("/", () => Results.Redirect("/Admin")).ExcludeFromDescription().AllowAnonymous();

app.MapRazorPages();
app.MapDefaultEndpoints();

app.Run();

public partial class Program;