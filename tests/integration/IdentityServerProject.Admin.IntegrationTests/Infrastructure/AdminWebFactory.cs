using System.Data.Common;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Options;
using Duende.IdentityServer.Services;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminWebFactory : WebApplicationFactory<Program>
{
    private SqliteConnection? _operationalConnection;
    internal string DatabaseConnectionString { get; init; } = "DataSource=:memory:";
    public ConfigurationDbCommandCounter IdentityCommands { get; } = new();
    public ConfigurationDbCommandCounter ConfigurationCommands { get; } = new();
    public ConfigurationDbCommandCounter PersistedGrantCommands { get; } = new();
    public RecordingBackChannelLogoutService BackChannelLogout { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("AllowedHosts", "localhost");

        builder.UseSetting("Clients:RazorClientUri", "https://localhost:5001");
        builder.UseSetting("Clients:BlazorClientUri", "https://localhost:5002");
        builder.UseSetting("Clients:RazorSecret", "secret");
        builder.UseSetting("Clients:BlazorSecret", "secret");
        builder.UseSetting("Seed:SysAdminPassword", "Password123!");
        builder.UseSetting("Seed:SysAdminEmail", "admin@sales.local");
        builder.UseSetting("Seed:TestUserPassword", "Password123!");
        builder.UseSetting("ConnectionStrings:IdentityDb", "Server=localhost;Database=dummy;");
        builder.UseSetting("ConnectionStrings:IdentityConfigDb", "Server=localhost;Database=dummy;");
        builder.UseSetting("ConnectionStrings:IdentityOperationalDb",
            "Server=localhost;Database=dummy;");

        builder.ConfigureLogging(logging => logging.ClearProviders());

        builder.ConfigureTestServices(services =>
        {
            var connection = new Lazy<SqliteConnection>(() =>
            {
                var database = new SqliteConnection(DatabaseConnectionString);
                database.Open();
                return database;
            });
            services.AddSingleton(_ => connection.Value);

            // Remove existing health checks to avoid duplicates
            var healthCheckDescriptors = services.Where(d => d.ServiceType == typeof(HealthCheckRegistration)).ToList();
            foreach (ServiceDescriptor descriptor in healthCheckDescriptors) services.Remove(descriptor);
            services.Configure<HealthCheckServiceOptions>(options => { options.Registrations.Clear(); });

            // Duende registers a background grant-cleanup service once EnableTokenCleanup is
            // on. WebApplicationFactory disposes hosts it never started, and that service
            // throws "Not started. Call Start first." from StopAsync in that case, failing
            // whichever test happened to own the factory — intermittently, because it depends
            // on whether that host was started first. Production wants the service running;
            // this harness only needs the option to still read as enabled.
            var tokenCleanupHosts = services
                .Where(d => d.ServiceType == typeof(IHostedService)
                            && d.ImplementationType?.Name == "TokenCleanupHost")
                .ToList();
            foreach (ServiceDescriptor descriptor in tokenCleanupHosts) services.Remove(descriptor);


            // Override IdentityServer DbContexts directly on the singletons
            ServiceDescriptor? configStoreOptions =
                services.FirstOrDefault(d => d.ServiceType == typeof(ConfigurationStoreOptions));
            if (configStoreOptions?.ImplementationInstance is ConfigurationStoreOptions configOptions)
                configOptions.ConfigureDbContext = b => b
                    .UseSqlite(connection.Value)
                    .AddInterceptors(ConfigurationCommands);

            var operationalConnection = new Lazy<SqliteConnection>(() =>
            {
                var database = new SqliteConnection("DataSource=:memory:");
                database.Open();
                _operationalConnection = database;
                return database;
            });

            ServiceDescriptor? opStoreOptions =
                services.FirstOrDefault(d => d.ServiceType == typeof(OperationalStoreOptions));
            if (opStoreOptions?.ImplementationInstance is OperationalStoreOptions opOptions)
                opOptions.ConfigureDbContext = b => b
                    .UseSqlite(operationalConnection.Value)
                    .AddInterceptors(PersistedGrantCommands);

            // Remove ApplicationDbContext to re-register it
            RemoveDbContext<ApplicationDbContext>(services);

            // Re-register ApplicationDbContext by manually instantiating it, 
            // bypassing any hidden Aspire AddDbContext/Pool extensions that might cache SQL Server
            services.AddScoped<ApplicationDbContext>(sp =>
            {
                var optionsBuilder = new DbContextOptionsBuilder<ApplicationDbContext>();
                optionsBuilder
                    .UseSqlite(sp.GetRequiredService<SqliteConnection>())
                    .AddInterceptors(IdentityCommands);
                return new ApplicationDbContext(optionsBuilder.Options);
            });

            // This harness creates a composite SQLite schema explicitly around host
            // construction. Production migration readiness is covered by real-SQL tests.
            services.AddScoped<IDatabaseSchemaReadinessValidator, TestingSchemaReadinessValidator>();

            // Isolate test Data Protection
            services.AddDataProtection().UseEphemeralDataProtectionProvider();

            services.RemoveAll<IBackChannelLogoutService>();
            services.AddSingleton<IBackChannelLogoutService>(BackChannelLogout);

            // Add test authentication handler
            services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "TestScheme";
                    options.DefaultChallengeScheme = "TestScheme";
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("TestScheme", options => { });
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        IHost host = base.CreateHost(builder);
        using IServiceScope scope = host.Services.CreateScope();

        // A restart reuses the complete schema kept alive by the test's anchor connection.
        if (scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().Database.EnsureCreated())
        {
            CreateTablesForSharedConnection(scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>());
        }

        scope.ServiceProvider.GetRequiredService<PersistedGrantDbContext>().Database.EnsureCreated();

        return host;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            Interlocked.Exchange(ref _operationalConnection, null)?.Dispose();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        SqliteConnection? connection = Interlocked.Exchange(ref _operationalConnection, null);
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }
    }

    private static void CreateTablesForSharedConnection(DbContext context)
    {
        var creator = (RelationalDatabaseCreator)
            context.Database.GetService<IDatabaseCreator>();
        creator.CreateTables();
    }

    private static void RemoveDbContext<TDbContext>(IServiceCollection services) where TDbContext : DbContext
    {
        var descriptors = services.Where(d =>
            d.ServiceType == typeof(DbContextOptions<TDbContext>) ||
            d.ServiceType == typeof(TDbContext) ||
            (d.ServiceType.IsGenericType && d.ServiceType.Name.StartsWith("IDbContextPool") &&
             d.ServiceType.GenericTypeArguments[0] == typeof(TDbContext)) ||
            (d.ServiceType.IsGenericType && d.ServiceType.GetGenericTypeDefinition() == typeof(IConfigureOptions<>) &&
             d.ServiceType.GenericTypeArguments[0] == typeof(DbContextOptions<TDbContext>))
        ).ToList();

        foreach (ServiceDescriptor descriptor in descriptors) services.Remove(descriptor);
    }

    public async Task RunInScopeAsync(Func<IServiceProvider, Task> action)
    {
        using IServiceScope scope = Services.CreateScope();

        await action(scope.ServiceProvider);
    }
}

public sealed class ConfigurationDbCommandCounter : DbCommandInterceptor
{
    private readonly object _gate = new();
    private readonly List<string> _commands = new();
    private readonly List<RowCounter> _selectRowCounters = new();
    private int _readCount;
    private readonly AsyncLocal<ConfigurationDbCommandCounter?> _capture = new();

    // EF pools contexts, so isolate observations by the async operation using them.
    public ConfigurationDbCommandCounter BeginCapture() => _capture.Value = new();
    private ConfigurationDbCommandCounter Current => _capture.Value ?? this;

    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_gate)
            {
                return _commands.ToArray();
            }
        }
    }

    public IReadOnlyList<int> SelectRowCounts
    {
        get
        {
            lock (_gate)
            {
                return _selectRowCounters.Select(c => c.Count).ToArray();
            }
        }
    }

    public int ReadCount => Volatile.Read(ref _readCount);

    public void Reset()
    {
        lock (_gate)
        {
            _commands.Clear();
            _selectRowCounters.Clear();
        }

        Interlocked.Exchange(ref _readCount, 0);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Current.CountRead(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Current.CountRead(command);
        return ValueTask.FromResult(result);
    }

    public override DbDataReader ReaderExecuted(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result)
    {
        return Current.WrapSelectReader(command, result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command,
        CommandExecutedEventData eventData,
        DbDataReader result,
        CancellationToken cancellationToken = default)
    {
        return ValueTask.FromResult(Current.WrapSelectReader(command, result));
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Current.Record(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Current.Record(command);
        return ValueTask.FromResult(result);
    }

    private void CountRead(DbCommand command)
    {
        Record(command);
        if (IsSelect(command))
        {
            Interlocked.Increment(ref _readCount);
        }
    }

    private DbDataReader WrapSelectReader(DbCommand command, DbDataReader reader)
    {
        if (!IsSelect(command))
            return reader;

        var counter = new RowCounter();
        lock (_gate)
        {
            _selectRowCounters.Add(counter);
        }

        return new RowCountingDbDataReader(reader, counter);
    }

    private static bool IsSelect(DbCommand command) =>
        command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase);

    private void Record(DbCommand command)
    {
        lock (_gate)
        {
            _commands.Add(command.CommandText);
        }
    }

    private sealed class RowCounter
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Increment() => Interlocked.Increment(ref _count);
    }

    private sealed class RowCountingDbDataReader(DbDataReader inner, RowCounter counter) : DbDataReader
    {
        public override bool Read()
        {
            bool hasRow = inner.Read();
            if (hasRow) counter.Increment();
            return hasRow;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            bool hasRow = await inner.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (hasRow) counter.Increment();
            return hasRow;
        }

        public override int Depth => inner.Depth;
        public override int FieldCount => inner.FieldCount;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int RecordsAffected => inner.RecordsAffected;
        public override object this[int ordinal] => inner[ordinal];
        public override object this[string name] => inner[name];
        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
        public override System.Collections.IEnumerator GetEnumerator() => inner.GetEnumerator();
        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => inner.GetName(ordinal);
        public override int GetOrdinal(string name) => inner.GetOrdinal(name);
        public override string GetString(int ordinal) => inner.GetString(ordinal);
        public override object GetValue(int ordinal) => inner.GetValue(ordinal);
        public override int GetValues(object[] values) => inner.GetValues(values);
        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => inner.IsDBNullAsync(ordinal, cancellationToken);
        public override bool NextResult() => inner.NextResult();
        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => inner.NextResultAsync(cancellationToken);
        public override void Close() => inner.Close();
        public override Task CloseAsync() => inner.CloseAsync();
        public override T GetFieldValue<T>(int ordinal) => inner.GetFieldValue<T>(ordinal);
        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => inner.GetFieldValueAsync<T>(ordinal, cancellationToken);
        public override Type GetProviderSpecificFieldType(int ordinal) => inner.GetProviderSpecificFieldType(ordinal);
        public override object GetProviderSpecificValue(int ordinal) => inner.GetProviderSpecificValue(ordinal);
        public override int GetProviderSpecificValues(object[] values) => inner.GetProviderSpecificValues(values);
        public override Stream GetStream(int ordinal) => inner.GetStream(ordinal);
        public override TextReader GetTextReader(int ordinal) => inner.GetTextReader(ordinal);
        public override System.Data.DataTable? GetSchemaTable() => inner.GetSchemaTable();
        public override Task<System.Data.DataTable?> GetSchemaTableAsync(CancellationToken cancellationToken = default) => inner.GetSchemaTableAsync(cancellationToken);
        public override int VisibleFieldCount => inner.VisibleFieldCount;
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}

public class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string mode = Request.Headers["X-Test-Auth"].ToString();
        if (string.Equals(mode, "anonymous", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, "admin-test-id"),
            new(ClaimTypes.Name, "admin@sales.local")
        };

        if (!string.Equals(mode, "non-admin", StringComparison.OrdinalIgnoreCase))
            claims.Add(new Claim(ClaimTypes.Role, Config.SysAdminRole));

        var identity = new ClaimsIdentity(claims, "TestScheme");
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, "TestScheme");

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        string returnUrl = Uri.EscapeDataString($"{Request.PathBase}{Request.Path}{Request.QueryString}");
        Response.Redirect($"/Account/Login?returnUrl={returnUrl}");
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.Redirect("/Account/AccessDenied");
        return Task.CompletedTask;
    }
}

internal sealed class TestingSchemaReadinessValidator : IDatabaseSchemaReadinessValidator
{
    public Task EnsureReadyAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}