using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     Outside Development the host must refuse to start when no signing certificate is
///     configured, rather than falling back to a developer signing credential. A fallback
///     starts cleanly, serves discovery, and issues tokens from a key nobody chose — there
///     is no symptom to notice, which is exactly why it needs a test rather than a comment.
/// </summary>
public sealed class SigningCredentialStartupTests : IDisposable
{
    private const string CertificatePassword = "signing-credential-startup-tests";
    private readonly string _certificatePath;

    public SigningCredentialStartupTests()
    {
        _certificatePath = Path.Combine(
            Path.GetTempPath(), $"identityserver-signing-tests-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(_certificatePath, CreateSelfSignedPkcs12(CertificatePassword));
    }

    public void Dispose()
    {
        if (File.Exists(_certificatePath)) File.Delete(_certificatePath);
    }

    [Fact]
    public async Task Should_FailStartupAndNameBothSettings_When_OutsideDevelopmentWithoutASigningCertificate()
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory =
            baseFactory.WithWebHostBuilder(ConfigureProduction(withSigningCertificate: false));

        Exception exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/Account/Login");
        });

        string report = exception.ToString();
        Assert.Contains("IdentityServer:SigningCertificatePath", report, StringComparison.Ordinal);
        Assert.Contains("IdentityServer:SigningCertificatePassword", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Should_ClearTheSigningCredentialGate_When_OutsideDevelopmentWithASigningCertificate()
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory =
            baseFactory.WithWebHostBuilder(ConfigureProduction(withSigningCertificate: true));

        Exception? exception = await Record.ExceptionAsync(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/Account/Login");
        });

        Assert.Null(exception);
    }

    private Action<IWebHostBuilder> ConfigureProduction(bool withSigningCertificate)
    {
        var settings = new Dictionary<string, string?>
        {
            // Program.cs demands this pair outside Development as well, and checks it before
            // the signing credential, so it has to be satisfied to reach the gate under test.
            ["IdentityServer:IssuerUri"] = "https://localhost",
            ["DataProtection:CertificatePath"] = _certificatePath,
            ["DataProtection:CertificatePassword"] = CertificatePassword
        };

        if (withSigningCertificate)
        {
            settings["IdentityServer:SigningCertificatePath"] = _certificatePath;
            settings["IdentityServer:SigningCertificatePassword"] = CertificatePassword;
        }

        return builder =>
        {
            // AdminWebFactory pins the environment to Testing; this runs after it and wins.
            builder.UseEnvironment("Production");

            // UseSetting, not ConfigureAppConfiguration: Program.cs reads these keys eagerly
            // off builder.Configuration while it runs, which is before ConfigureAppConfiguration
            // delegates are applied. Only host settings are in place that early.
            foreach ((string key, string? value) in settings) builder.UseSetting(key, value);
        };
    }

    private static byte[] CreateSelfSignedPkcs12(string password)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=identityserver-signing-tests", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.Export(X509ContentType.Pkcs12, password);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("password")]
    [InlineData("invalid")]
    public void Should_StopStartup_When_DataProtectionInvalidCertificateConfiguration(string missing)
    {
        using var root = new AdminWebFactory();
        using var factory = root.WithWebHostBuilder(builder =>
        {
            ConfigureProduction(true)(builder);
            if (missing == "path") builder.UseSetting("DataProtection:CertificatePath", "");
            else builder.UseSetting("DataProtection:CertificatePassword", missing == "invalid" ? "wrong" : "");
        });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains(missing == "invalid" ? "Data Protection certificate could not be loaded" : "DataProtection:CertificatePath", error.Message);
    }

    [Theory]
    [InlineData("ConnectionStrings:IdentityConfigDb")]
    [InlineData("ConnectionStrings:IdentityOperationalDb")]
    public void Should_StopStartupAndNameTheKey_When_IdentityServerStoreConnectionStringMissing(string key)
    {
        using var root = new AdminWebFactory();
        using WebApplicationFactory<Program> factory =
            root.WithWebHostBuilder(builder => builder.UseSetting(key, ""));

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains(key, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("IdentityServer:Caching:ClientStoreExpirationSeconds", "0", "IdentityServer:Caching")]
    [InlineData("IdentityServer:BackChannelLogout:TimeoutSeconds", "0", "IdentityServer:BackChannelLogout")]
    [InlineData("IdentityServer:BackChannelLogout:MaxConcurrency", "0", "IdentityServer:BackChannelLogout")]
    [InlineData("IdentityServer:BackChannelLogout:MaxConcurrency", "33", "IdentityServer:BackChannelLogout")]
    public void Should_StopStartup_When_InvalidOptions(string setting, string value, string section)
    {
        using var root = new AdminWebFactory();
        using var factory = root.WithWebHostBuilder(builder => builder.UseSetting(setting, value));
        var error = Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains(section, error.Message);
    }
}
