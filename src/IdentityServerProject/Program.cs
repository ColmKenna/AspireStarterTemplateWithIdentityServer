using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using IdentityServerProject;
using IdentityServerProject.Configuration;
using IdentityServerProject.Data;
using IdentityServerProject.Data.Adapters;
using IdentityServerProject.Email;
using IdentityServerProject.Security;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Diagnostics;
using IdentityServerProject.Services.Roles;
using IdentityServerProject.Services.SecretReveals;
using IdentityServerProject.Services.Users;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();

builder.AddSqlServerDbContext<ApplicationDbContext>("IdentityDb");

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();

IDataProtectionBuilder dataProtection = builder.Services
    .AddDataProtection()
    .SetApplicationName("IdentityServerProject")
    .PersistKeysToDbContext<ApplicationDbContext>();

bool isDevelopmentOrTesting =
    builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing");

if (!isDevelopmentOrTesting)
{
    X509Certificate2 certificate = Pkcs12CertificateLoader.LoadFromConfiguration(
        builder.Configuration,
        "DataProtection:CertificatePath",
        "DataProtection:CertificatePassword",
        builder.Environment.ContentRootPath,
        "Data Protection certificate");
    dataProtection.ProtectKeysWithCertificate(certificate);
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
        options => options.IsTimeoutValid,
        $"IdentityServer:BackChannelLogout:TimeoutSeconds must be between {BackChannelLogoutOptions.MinTimeoutSeconds} and {BackChannelLogoutOptions.MaxTimeoutSeconds}.")
    .Validate(
        options => options.IsMaxConcurrencyValid,
        $"IdentityServer:BackChannelLogout:MaxConcurrency must be between {BackChannelLogoutOptions.MinMaxConcurrency} and {BackChannelLogoutOptions.MaxMaxConcurrency}.")
    .ValidateOnStart();

BackChannelLogoutOptions backChannelLogoutOptions = builder.Configuration
    .GetSection(BackChannelLogoutOptions.SectionName)
    .Get<BackChannelLogoutOptions>() ?? new BackChannelLogoutOptions();

BackChannelLogoutPolicy backChannelLogoutPolicy =
    BackChannelLogoutPolicy.Create(isDevelopmentOrTesting, backChannelLogoutOptions);
builder.Services.AddSingleton(backChannelLogoutPolicy);

builder.Services.AddOptions<EmailOptions>()
    .Bind(builder.Configuration.GetSection(EmailOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<AccountOptions>()
    .Bind(builder.Configuration.GetSection(AccountOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate<IOptions<EmailOptions>>(
        (accounts, email) => !accounts.AllowRegistration || email.Value.IsConfigured,
        "Accounts:AllowRegistration needs an email server. Set Email:Host and Email:FromAddress.")
    .ValidateOnStart();

builder.Services.AddSingleton<IEmailTransport, SmtpEmailTransport>();
builder.Services.AddSingleton<EmailDeliveryService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailDeliveryService>());
builder.Services.AddSingleton<AccountEmailSender>();

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        // Accounts created by an administrator or by seeding are already confirmed.
        options.SignIn.RequireConfirmedEmail = true;
        options.Password.RequiredLength = 8;
        options.User.RequireUniqueEmail = true;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// How long the links in confirmation and password reset emails work.
builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
    options.TokenLifespan = TimeSpan.FromHours(3));

builder.Services.AddExternalProviders(builder.Configuration);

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

// The short-lived cookies that carry a sign-in between its steps.
foreach (string scheme in new[] { IdentityConstants.ExternalScheme, IdentityConstants.TwoFactorUserIdScheme })
    builder.Services.Configure<CookieAuthenticationOptions>(scheme, options =>
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always);

// Read eagerly so a missing value stops the host here, naming the key, rather than surfacing
// later as a connection failure against some other server. EF tooling does not need these:
// the design-time factories under Data/Factories supply their own connection strings.
string configurationStoreConnectionString = builder.Configuration.Required("ConnectionStrings:IdentityConfigDb");
string operationalStoreConnectionString = builder.Configuration.Required("ConnectionStrings:IdentityOperationalDb");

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
            configurationStoreConnectionString,
            sql => sql
                .MigrationsAssembly(typeof(Program).Assembly.FullName)
                .EnableRetryOnFailure());
    })
    .AddConfigurationStoreCache()
    .AddOperationalStore(options =>
    {
        options.ConfigureDbContext = db => db.UseSqlServer(
            operationalStoreConnectionString,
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
    X509Certificate2 cert = Pkcs12CertificateLoader.LoadFromConfiguration(
        builder.Configuration,
        "IdentityServer:SigningCertificatePath",
        "IdentityServer:SigningCertificatePassword",
        builder.Environment.ContentRootPath,
        "signing certificate");
    isBuilder.AddSigningCredential(cert);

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

    UserManager<ApplicationUser> userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
    RoleManager<IdentityRole> roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

    // All seed credentials are development-only values now that runtime admin bootstrapping
    // is decoupled into --bootstrap-admin. They are demanded when this seed runs, not on every start.
    await SeedData.SeedSysAdminAsync(
        userManager,
        roleManager,
        app.Configuration.Required("Seed:SysAdminEmail"),
        app.Configuration.Required("Seed:SysAdminPassword"));

    if (!string.IsNullOrWhiteSpace(app.Configuration["Seed:TestUserPassword"]))
        await SeedData.SeedTestUserAsync(
            userManager,
            app.Configuration.Required("Seed:TestUserEmail"),
            app.Configuration.Required("Seed:TestUserPassword"));

    IReadOnlyList<SeedClientSpec> seedClients = SeedClientSpec.FromConfiguration(app.Configuration);
    if (seedClients.Count > 0)
        await SeedData.SeedClientsAndResourcesAsync(
            services.GetRequiredService<ConfigurationDbContext>(),
            seedClients,
            TokenLifetimes.FromConfiguration(app.Configuration));
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseStatusCodePagesWithReExecute("/Error");
    app.UseHsts();
}

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();
app.UseCompressedStaticAssets();

app.UseRouting();
app.UseAuthentication();
app.UseIdentityServer();
app.UseAuthorization();

// Anonymous on purpose: challenging here would hand the login page returnUrl=/ when the
// console is where the user is actually going. The challenge happens at /Admin instead.
// Someone signed in without the administrator role would only be refused there.
app.MapGet("/", (ClaimsPrincipal user) => Results.Redirect(
        user.Identity?.IsAuthenticated == true && !user.IsInRole(Config.SysAdminRole) ? "/Account/Manage" : "/Admin"))
    .ExcludeFromDescription()
    .AllowAnonymous();

app.MapRazorPages();
app.MapDefaultEndpoints();

app.Run();

public sealed partial class Program;
