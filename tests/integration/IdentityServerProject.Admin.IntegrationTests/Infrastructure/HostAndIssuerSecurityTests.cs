using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

/// <summary>
///     Verifies that untrusted <c>Host</c> headers are rejected with <c>400 Bad Request</c>
///     before redirect or IdentityServer middleware runs, that <c>IdentityServer:IssuerUri</c>
///     pins the OIDC discovery <c>issuer</c>, and that non-Development/non-Testing environments
///     refuse to start without explicit <c>AllowedHosts</c> and an HTTPS
///     <c>IdentityServer:IssuerUri</c>.
/// </summary>
public sealed class HostAndIssuerSecurityTests : IDisposable
{
    private const string CertificatePassword = "host-and-issuer-security-tests";
    private readonly string _certificatePath;

    public HostAndIssuerSecurityTests()
    {
        _certificatePath = Path.Combine(
            Path.GetTempPath(), $"identityserver-host-issuer-tests-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(_certificatePath, CreateSelfSignedPkcs12(CertificatePassword));
    }

    public void Dispose()
    {
        if (File.Exists(_certificatePath)) File.Delete(_certificatePath);
    }

    [Fact]
    public async Task DiscoveryEndpoint_WithUntrustedHostHeader_Returns400AndDoesNotReflectHost()
    {
        using var factory = new AdminWebFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        using var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/openid-configuration");
        request.Headers.Host = "evil.example";

        using HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.DoesNotContain("evil.example", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlainHttpAdminRequest_WithUntrustedHostHeader_Returns400WithoutHttpsRedirect()
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureServices(services =>
            {
                services.Configure<HttpsRedirectionOptions>(options => options.HttpsPort = 443);
            });
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });

        // Baseline: a trusted localhost plain-HTTP request redirects to https://localhost/Admin.
        using (HttpResponseMessage trustedResponse = await client.GetAsync("/Admin"))
        {
            Assert.Equal(HttpStatusCode.TemporaryRedirect, trustedResponse.StatusCode);
            Assert.Equal("https://localhost/Admin", trustedResponse.Headers.Location?.ToString());
        }

        // Untrusted Host header must be rejected by HostFilteringMiddleware before UseHttpsRedirection.
        using var forgedRequest = new HttpRequestMessage(HttpMethod.Get, "/Admin");
        forgedRequest.Headers.Host = "evil.example";

        using HttpResponseMessage forgedResponse = await client.SendAsync(forgedRequest);
        string body = await forgedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, forgedResponse.StatusCode);
        Assert.Null(forgedResponse.Headers.Location);
        Assert.DoesNotContain("evil.example", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DiscoveryEndpoint_WithConfiguredIssuerUri_EmitsConfiguredIssuer()
    {
        const string configuredIssuer = "https://auth.example.com";

        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("IdentityServer:IssuerUri", configuredIssuer);
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        using HttpResponseMessage response = await client.GetAsync("/.well-known/openid-configuration");
        response.EnsureSuccessStatusCode();

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string? issuer = document.RootElement.GetProperty("issuer").GetString();

        Assert.Equal(configuredIssuer, issuer);
    }

    [Theory]
    [InlineData("Production", "")]
    [InlineData("Production", "   ")]
    [InlineData("Production", "*")]
    [InlineData("Production", "auth.example.com;*")]
    [InlineData("Production", "*.example.com")]
    [InlineData("Staging", "*")]
    public async Task OutsideDevelopmentAndTesting_WithBlankOrWildcardAllowedHosts_StartupFails(
        string environmentName,
        string allowedHosts)
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(
            ConfigureNonDevelopment(
                environmentName,
                allowedHosts: allowedHosts,
                issuerUri: "https://auth.example.com"));

        Exception exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/Account/Login");
        });

        Assert.Contains("AllowedHosts", exception.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production", null)]
    [InlineData("Production", "")]
    [InlineData("Production", "http://auth.example.com")]
    [InlineData("Production", "not-a-uri")]
    [InlineData("Staging", null)]
    [InlineData("Staging", "http://staging.example.com")]
    public async Task OutsideDevelopmentAndTesting_WithMissingOrNonHttpsIssuerUri_StartupFails(
        string environmentName,
        string? issuerUri)
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(
            ConfigureNonDevelopment(
                environmentName,
                allowedHosts: "auth.example.com",
                issuerUri: issuerUri));

        Exception exception = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false
            });
            await client.GetAsync("/Account/Login");
        });

        Assert.Contains("IdentityServer:IssuerUri", exception.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OutsideDevelopmentAndTesting_WithExplicitAllowedHostsAndHttpsIssuerUri_ClearsStartupGates()
    {
        using var baseFactory = new AdminWebFactory();
        using WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(
            ConfigureNonDevelopment(
                "Production",
                allowedHosts: "auth.example.com",
                issuerUri: "https://auth.example.com"));

        Exception? exception = await Record.ExceptionAsync(async () =>
        {
            using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("https://auth.example.com")
            });
            await client.GetAsync("/.well-known/openid-configuration");
        });

        string report = exception?.ToString() ?? string.Empty;
        Assert.DoesNotContain("AllowedHosts", report, StringComparison.Ordinal);
        Assert.DoesNotContain("IdentityServer:IssuerUri", report, StringComparison.Ordinal);
    }

    private Action<IWebHostBuilder> ConfigureNonDevelopment(
        string environmentName,
        string? allowedHosts,
        string? issuerUri)
    {
        var settings = new Dictionary<string, string?>
        {
            ["DataProtection:CertificatePath"] = _certificatePath,
            ["DataProtection:CertificatePassword"] = CertificatePassword,
            ["IdentityServer:SigningCertificatePath"] = _certificatePath,
            ["IdentityServer:SigningCertificatePassword"] = CertificatePassword,
            ["AllowedHosts"] = allowedHosts
        };

        if (issuerUri is not null)
            settings["IdentityServer:IssuerUri"] = issuerUri;

        return builder =>
        {
            builder.UseEnvironment(environmentName);
            foreach ((string key, string? value) in settings) builder.UseSetting(key, value);
        };
    }

    private static byte[] CreateSelfSignedPkcs12(string password)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=identityserver-host-issuer-tests", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        return certificate.Export(X509ContentType.Pkcs12, password);
    }
}
