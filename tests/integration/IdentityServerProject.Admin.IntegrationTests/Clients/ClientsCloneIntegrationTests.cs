using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Validation;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.AuditLogs;
using IdentityServerProject.Services.Caching;
using IdentityServerProject.Services.Clients;
using IdentityServerProject.Services.Validation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Client = Duende.IdentityServer.Models.Client;
using IdentityResource = Duende.IdentityServer.Models.IdentityResource;

namespace IdentityServerProject.Admin.IntegrationTests.Clients;

public class ClientsCloneIntegrationTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public ClientsCloneIntegrationTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private async Task SeedIdentityScopesAsync()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            if (!await db.IdentityResources.AnyAsync(resource => resource.Name == "openid"))
            {
                db.IdentityResources.Add(new IdentityResource("openid", new[] { "sub" }).ToEntity());
                db.IdentityResources.Add(new IdentityResource("profile", new[] { "name" }).ToEntity());
                await db.SaveChangesAsync();
            }
        });
    }

    [Fact]
    public async Task Should_ExecuteEightReadCommandsWithoutPrefetch_When_ClonePageWithValidPost()
    {
        await SeedIdentityScopesAsync();
        string tag = Guid.NewGuid().ToString("N");
        string sourceClientId = $"clone-page-source-{tag}";
        string clonedClientId = $"clone-page-target-{tag}";

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = sourceClientId,
                ClientName = "Clone Page Source",
                Description = "Clone page description",
                RequirePkce = true,
                RequireClientSecret = false,
                AllowedGrantTypes = new List<string> { "authorization_code" },
                RedirectUris = new List<string> { "https://clonepage.example/signin" },
                PostLogoutRedirectUris = new List<string> { "https://clonepage.example/signout" },
                AllowedCorsOrigins = new List<string> { "https://clonepage.example" },
                AllowedScopes = new List<string> { "openid", "profile" },
                Properties = new Dictionary<string, string> { ["clone-prop"] = "clone-value" }
            }.ToEntity());
            await db.SaveChangesAsync();
        });

        using HttpClient httpClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var capture = _factory.ConfigurationCommands;
        int beforeGet = capture.ReadCount;
        using HttpResponseMessage getResponse = await httpClient.GetAsync($"/Admin/Clients/Clone/{sourceClientId}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
        Assert.Equal(1, capture.ReadCount - beforeGet);

        string html = await getResponse.Content.ReadAsStringAsync();
        IBrowsingContext browsingContext = BrowsingContext.New(AngleSharp.Configuration.Default);
        IDocument document = await browsingContext.OpenAsync(req => req.Content(html));
        var tokenInput = document.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);
        string? antiforgeryCookie = getResponse.Headers.GetValues("Set-Cookie")
            .FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        Assert.NotNull(antiforgeryCookie);

        var formValues = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = tokenInput!.Value,
            ["Input.ClientId"] = clonedClientId,
            ["Input.ClientName"] = "Cloned Via Page",
            ["Input.Description"] = "Cloned description"
        };

        var postRequest = new HttpRequestMessage(HttpMethod.Post, $"/Admin/Clients/Clone/{sourceClientId}")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        postRequest.Headers.Add("Cookie", antiforgeryCookie!);

        int beforePost = capture.ReadCount;
        using HttpResponseMessage postResponse = await httpClient.SendAsync(postRequest);
        Assert.Equal(HttpStatusCode.Redirect, postResponse.StatusCode);
        Assert.Equal(8, capture.ReadCount - beforePost);

    }

    [Fact]
    public async Task Should_ReturnNotFound_When_ClonePageWithMissingSource()
    {
        using var httpClient = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var (token, cookie) = await HtmlTestHelpers.ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Clients/Create");
        using var request = HtmlTestHelpers.CreatePostWithAntiforgery("/Admin/Clients/Clone/missing-source-page", cookie,
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Input.ClientId"] = $"clone-missing-page-{Guid.NewGuid():N}",
                ["Input.ClientName"] = "Missing Source Clone"
            }));
        using var response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
