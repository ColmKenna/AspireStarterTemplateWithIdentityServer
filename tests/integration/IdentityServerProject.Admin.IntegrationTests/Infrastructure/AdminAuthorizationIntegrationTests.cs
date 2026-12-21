using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

public class AdminAuthorizationIntegrationTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public AdminAuthorizationIntegrationTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Should_RedirectToLogin_When_AnonymousRequestToAdminRoute()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        HttpResponseMessage response = await client.GetAsync("/Admin/Clients");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.StartsWith("/Account/Login?returnUrl=", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_BeRedirectedToAccessDenied_When_AuthenticatedNonAdminToAdminRoute()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Auth", "non-admin");

        HttpResponseMessage response = await client.GetAsync("/Admin/Clients");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Account/AccessDenied", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Should_ExplainTheMissingAdminPermission_When_AccessDeniedPage()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Auth", "non-admin");

        HttpResponseMessage response = await client.GetAsync("/Account/AccessDenied");
        string content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("does not have permission", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_BeAllowed_When_SysAdminToAdminRoute()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/Admin/Clients");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Should_RequireTheSysAdminOnlyPolicy_When_EveryAdminRazorPage()
    {
        var adminPageEndpoints = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Select(endpoint => new
            {
                Page = endpoint.Metadata.GetMetadata<PageActionDescriptor>(),
                Authorization = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            })
            .Where(endpoint =>
                endpoint.Page?.ViewEnginePath.StartsWith("/Admin/", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.NotEmpty(adminPageEndpoints);
        Assert.All(adminPageEndpoints, endpoint =>
            Assert.Contains(endpoint.Authorization, authorization => authorization.Policy == "SysAdminOnly"));
    }

    [Theory]
    [InlineData("non-admin")]
    [InlineData("anonymous")]
    public async Task Should_SendLoginToTheConsoleRoot_When_AccessDeniedPageWithoutAReturnUrl(string identity)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Auth", identity);

        HttpResponseMessage response = await client.GetAsync("/Account/AccessDenied");
        string content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/Account/Login?returnUrl=%2FAdmin", content);
    }

    [Theory]
    [InlineData("non-admin")]
    [InlineData("anonymous")]
    public async Task Should_SendLoginBackToTheRefusedPage_When_AccessDeniedPageWithAReturnUrl(string identity)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Auth", identity);

        HttpResponseMessage response = await client.GetAsync(
            "/Account/AccessDenied?ReturnUrl=%2FAdmin%2FClients");
        string content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/Account/Login?returnUrl=%2FAdmin%2FClients", content);
    }

    [Theory]
    [InlineData("non-admin")]
    [InlineData("anonymous")]
    public async Task Should_FallBackToTheConsoleRoot_When_AccessDeniedPageWithABlankReturnUrl(string identity)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Auth", identity);

        HttpResponseMessage response = await client.GetAsync("/Account/AccessDenied?ReturnUrl=%20");
        string content = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("/Account/Login?returnUrl=%2FAdmin", content);
    }
}
