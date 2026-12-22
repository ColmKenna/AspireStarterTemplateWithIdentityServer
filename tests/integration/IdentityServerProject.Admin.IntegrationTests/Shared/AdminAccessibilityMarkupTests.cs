using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using IdentityServerProject.Services.Diagnostics;
using Microsoft.AspNetCore.TestHost;
using Moq;
using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

public class AdminAccessibilityMarkupTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;
    private readonly HttpClient _client;

    public AdminAccessibilityMarkupTests(AdminWebFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    private static string GetVisibleAccessibleText(IElement root)
    {
        var parts = new List<string>();
        CollectVisibleText(root, parts);
        return string.Join(" ", parts);
    }

    private static void CollectVisibleText(INode node, List<string> parts)
    {
        if (node is IElement el)
        {
            if (string.Equals(el.GetAttribute("aria-hidden"), "true", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        if (node is IText textNode)
        {
            string trimmed = textNode.Data.Trim();
            if (trimmed.Length > 0)
            {
                parts.Add(trimmed);
            }
            return;
        }

        foreach (INode child in node.ChildNodes)
        {
            CollectVisibleText(child, parts);
        }
    }

    [Fact]
    public async Task Should_RenderStructuredTitles_When_AllTwelveDetailAndSubEditorPages()
    {
        string clientId = $"a11y-client-{Guid.NewGuid():N}";
        const string clientName = "Customer Portal";
        string apiName = $"orders.api.{Guid.NewGuid():N}";
        string apiScopeName = $"orders.read.{Guid.NewGuid():N}";
        string identityResourceName = $"profile.{Guid.NewGuid():N}";
        string userName = $"alice_{Guid.NewGuid():N}";
        string userId = string.Empty;

        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(new Client
            {
                ClientId = clientId,
                ClientName = clientName,
                Enabled = true,
                ProtocolType = "oidc",
                AllowedGrantTypes = [new ClientGrantType { GrantType = "authorization_code" }]
            });
            configDb.ApiResources.Add(new ApiResource
            {
                Name = apiName,
                DisplayName = "Orders API",
                Enabled = true
            });
            configDb.ApiScopes.Add(new ApiScope
            {
                Name = apiScopeName,
                DisplayName = "Read Orders",
                Enabled = true
            });
            configDb.IdentityResources.Add(new IdentityResource
            {
                Name = identityResourceName,
                DisplayName = "Profile",
                Enabled = true
            });
            await configDb.SaveChangesAsync();

            UserManager<ApplicationUser> userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
            var user = new ApplicationUser
            {
                UserName = userName,
                Email = $"{userName}@example.com",
                EmailConfirmed = true
            };
            IdentityResult result = await userManager.CreateAsync(user, "Password123!");
            Assert.True(result.Succeeded);
            userId = user.Id;
        });

        var expectedTitles = new (string Url, string ExpectedTitle)[]
        {
            ($"/Admin/Clients/Details/{clientId}", $"{clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/Basics/{clientId}", $"Basics - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/Authentication/{clientId}", $"Authentication - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/Permissions/{clientId}", $"Permissions - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/Secrets/{clientId}", $"Secrets - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/TokenSettings/{clientId}", $"Token Settings - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Clients/Clone/{clientId}", $"Clone - {clientName} - Clients - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Apis/Editor?name={apiName}", $"{apiName} - API Resources - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/ApiScopes/Edit?name={apiScopeName}", $"{apiScopeName} - API Scopes - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/IdentityResources/Edit?name={identityResourceName}", $"{identityResourceName} - Identity Resources - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Users/Details?id={userId}", $"{userName} - Users - {AdminWebFactory.ApplicationName}"),
            ($"/Admin/Users/ResetPassword/{userId}", $"Reset Password - {userName} - Users - {AdminWebFactory.ApplicationName}")
        };

        foreach ((string url, string expectedTitle) in expectedTitles)
        {
            using HttpResponseMessage response = await _client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            IDocument doc = await GetDocumentAsync(response);
            Assert.Equal(expectedTitle, doc.Title);
        }
    }

    [Fact]
    public async Task Should_BeAriaHidden_When_BrandIconsInAdminLayoutAndAuthCardHeader()
    {
        using HttpResponseMessage adminResponse = await _client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        IDocument adminDoc = await GetDocumentAsync(adminResponse);

        IElement? adminBrandIcon = adminDoc.QuerySelector("aside.sidebar .brand-icon");
        Assert.NotNull(adminBrandIcon);
        Assert.Equal("true", adminBrandIcon!.GetAttribute("aria-hidden"));

        using HttpClient anonClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
        anonClient.DefaultRequestHeaders.Add("X-Test-Auth", "anonymous");

        using HttpResponseMessage loginResponse = await anonClient.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, loginResponse.StatusCode);
        IDocument loginDoc = await GetDocumentAsync(loginResponse);

        IElement? authBrandIcon = loginDoc.QuerySelector(".auth-card-header .brand-icon");
        Assert.NotNull(authBrandIcon);
        Assert.Equal("true", authBrandIcon!.GetAttribute("aria-hidden"));
    }

    [Fact]
    public async Task Should_HideStatusBulletAndCardActionArrowsFromScreenReaders_When_ClientsDetails()
    {
        string clientId = $"a11y-glyphs-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.Clients.Add(new Client
            {
                ClientId = clientId,
                ClientName = "Glyph Check Client",
                Enabled = true,
                ProtocolType = "oidc",
                AllowedGrantTypes = [new ClientGrantType { GrantType = "authorization_code" }]
            });
            await configDb.SaveChangesAsync();
        });

        using HttpResponseMessage response = await _client.GetAsync($"/Admin/Clients/Details/{clientId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument doc = await GetDocumentAsync(response);

        IElement? statusBadge = doc.QuerySelector(".status-badge");
        Assert.NotNull(statusBadge);
        Assert.Equal("Active", GetVisibleAccessibleText(statusBadge!));
        Assert.DoesNotContain("•", statusBadge.TextContent);

        var actionLinks = doc.QuerySelectorAll("a.card-action-link").ToList();
        Assert.Equal(5, actionLinks.Count);
        foreach (IElement link in actionLinks)
        {
            string accessibleText = GetVisibleAccessibleText(link);
            Assert.DoesNotContain("→", accessibleText);
            Assert.NotNull(link.QuerySelector("span[aria-hidden='true']"));
        }
    }

    [Fact]
    public async Task Should_WrapDiagnosticsAlertArrowInAriaHiddenSpan_When_AdminDashboard()
    {
        var mock = new Mock<IDiagnosticsService>();
        mock.Setup(s => s.GetDashboardDiagnosticsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DiagnosticsModel { SigningKeyId = null, StoreHealth = [] });
        await using var host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton(mock.Object)));
        using var client = host.CreateClient();
        using var response = await client.GetAsync("/Admin");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument doc = await GetDocumentAsync(response);

        Assert.Equal($"Admin Dashboard - {AdminWebFactory.ApplicationName}", doc.Title);

        IElement? alertLink = doc.QuerySelector("a.dashboard-alert-link");
        Assert.NotNull(alertLink);
        Assert.DoesNotContain("\u2192", GetVisibleAccessibleText(alertLink));
        Assert.NotNull(alertLink.QuerySelector("span[aria-hidden='true']"));
    }

    [Fact]
    public async Task Should_UseAriaHiddenSvgIconsAndNoRawEmojis_When_SecretRevealBanner()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            if (!configDb.IdentityResources.Any(r => r.Name == "openid"))
            {
                configDb.IdentityResources.Add(new IdentityResource
                {
                    Name = "openid",
                    DisplayName = "Your user identifier",
                    Enabled = true
                });
                await configDb.SaveChangesAsync();
            }
        });

        using HttpResponseMessage getCreate = await _client.GetAsync("/Admin/Clients/Create");
        Assert.Equal(HttpStatusCode.OK, getCreate.StatusCode);
        IDocument createDoc = await GetDocumentAsync(getCreate);
        var tokenInput = createDoc.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);
        string cookie = string.Join("; ", getCreate.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]));

        string clientId = $"a11y-secret-{Guid.NewGuid():N}";
        var postRequest = new HttpRequestMessage(HttpMethod.Post, "/Admin/Clients/Create")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = tokenInput!.Value,
                ["Input.ClientId"] = clientId,
                ["Input.ClientName"] = "Secret Banner A11y Client",
                ["Input.SelectedPreset"] = "web",
                ["Input.RequirePkce"] = "true",
                ["Input.RequireClientSecret"] = "true",
                ["Input.GrantTypes"] = "authorization_code",
                ["Input.RedirectUris"] = "https://localhost:5001/signin-oidc",
                ["Input.AllowedScopes"] = "openid"
            })
        };
        postRequest.Headers.Add("Cookie", cookie);

        using HttpResponseMessage postResponse = await _client.SendAsync(postRequest);
        Assert.Equal(HttpStatusCode.Redirect, postResponse.StatusCode);

        var getReveal = new HttpRequestMessage(HttpMethod.Get, postResponse.Headers.Location);
        string responseCookies = postResponse.Headers.Contains("Set-Cookie")
            ? string.Join("; ", postResponse.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]))
            : cookie;
        getReveal.Headers.Add("Cookie", responseCookies);

        using HttpResponseMessage revealResponse = await _client.SendAsync(getReveal);
        Assert.Equal(HttpStatusCode.OK, revealResponse.StatusCode);
        IDocument revealDoc = await GetDocumentAsync(revealResponse);

        IElement? banner = revealDoc.QuerySelector("#secret-reveal-banner");
        Assert.NotNull(banner);
        Assert.DoesNotContain("🔑", banner!.TextContent);
        Assert.DoesNotContain("⚠", banner.TextContent);

        IElement? titleIcon = banner.QuerySelector(".secret-reveal-title svg[aria-hidden='true']");
        Assert.NotNull(titleIcon);

        IElement? warningIcon = banner.QuerySelector(".secret-reveal-warning svg[aria-hidden='true']");
        Assert.NotNull(warningIcon);
    }
}
