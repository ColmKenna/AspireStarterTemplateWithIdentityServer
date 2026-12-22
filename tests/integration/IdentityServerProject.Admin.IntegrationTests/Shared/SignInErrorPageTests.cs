using System.Net;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Accounts;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

/// <summary>
///     IdentityServer sends the browser to an error page when it can't return an error to the
///     application, for example because it doesn't know the application.
/// </summary>
public class SignInErrorPageTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    private const string UnknownClientRequest =
        "/connect/authorize?client_id=no-such-client&response_type=code&scope=openid&redirect_uri=https%3A%2F%2Fapp.example.test%2Fsignin-oidc";

    private const string Heading = "Sign-in did not work";

    [Fact]
    public async Task Should_ExplainFailure_When_SignInRequestIsRefused()
    {
        const string traceId = "0af7651916cd43dd8448eb211c80319c";
        using HttpClient client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, UnknownClientRequest);
        request.Headers.Add("traceparent", $"00-{traceId}-b7ad6b7169203331-01");

        using HttpResponseMessage refused = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.SeeOther, refused.StatusCode);
        using HttpResponseMessage response = await client.GetAsync(refused.Headers.Location);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument page = await GetDocumentAsync(response);
        Assert.Equal(Heading, page.QuerySelector("h1")?.TextContent);
        string[] details = page.QuerySelectorAll("code").Select(code => code.TextContent).ToArray();
        Assert.Contains("unauthorized_client", details);
        Assert.Contains(details, detail => detail.Contains(traceId, StringComparison.Ordinal));

        // The reason describes how this site is set up, so it is for developers only.
        Assert.DoesNotContain("Unknown client", page.Body!.TextContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_ExplainFailure_When_UserIsAlreadySignedIn()
    {
        using var site = new AccountSite();
        await site.CreateUserAsync("alice@example.com");
        using Browser browser = site.OpenBrowser();
        await browser.SignInAsync("alice@example.com");

        await browser.OpenAsync(UnknownClientRequest);

        Assert.StartsWith("/Error?errorId=", browser.Location);
        Assert.Equal(Heading, browser.Page.QuerySelector("h1")?.TextContent);
    }

    [Theory]
    [InlineData("/Error")]
    [InlineData("/Error?errorId=")]
    [InlineData("/Error?errorId=not-a-real-id")]
    public async Task Should_ShowGeneralError_When_NoSignInErrorIsFound(string url)
    {
        using HttpClient client = CreateClient();

        using HttpResponseMessage response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument page = await GetDocumentAsync(response);
        Assert.Equal("Error.", page.QuerySelector("h1")?.TextContent);
    }

    private HttpClient CreateClient()
    {
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");
        return client;
    }
}
