using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IdentityServerProject.Admin.IntegrationTests.IdentityResources;

public class IdentityResourcesEditIntegrationTests : IClassFixture<AdminWebFactory>, IDisposable
{
    private readonly HttpClient _client;
    private readonly AdminWebFactory _factory;

    public IdentityResourcesEditIntegrationTests(AdminWebFactory factory)
    {
        _factory = factory;
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    public void Dispose()
    {
        _client.Dispose();
    }

    private async Task<(string Token, string Cookie)> GetAntiforgeryTokenAndCookieAsync(string resourceName)
    {
        using HttpResponseMessage getResponse = await _client.GetAsync($"/Admin/IdentityResources/Edit?name={resourceName}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);

        IDocument doc = await GetDocumentAsync(getResponse);
        var tokenInput = doc.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);

        IEnumerable<string> cookies = getResponse.Headers.GetValues("Set-Cookie");
        string? cookie = cookies.FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery"));
        Assert.NotNull(cookie);

        return (tokenInput!.Value, cookie!);
    }

    [Fact]
    public async Task Should_Return200OKAndRenderEditFormWithClaims_When_OnGet()
    {
        // Pre-create a test resource
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            var resource = new IdentityResource
            {
                Name = "test.resource",
                DisplayName = "Test Resource",
                Description = "A test resource",
                Enabled = true,
                UserClaims = new List<IdentityResourceClaim>
                {
                    new() { Type = "email" },
                    new() { Type = "phone_number" }
                }
            };
            configDb.IdentityResources.Add(resource);
            await configDb.SaveChangesAsync();
        });

        using HttpResponseMessage response = await _client.GetAsync("/Admin/IdentityResources/Edit?name=test.resource");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument doc = await GetDocumentAsync(response);

        IElement? title = doc.QuerySelector(".hero-title");
        Assert.NotNull(title);
        Assert.Contains("test.resource", title.TextContent);

        IElement? displayNameInput = doc.QuerySelector("input[name='Input.DisplayName']");
        Assert.NotNull(displayNameInput);
        Assert.Equal("Test Resource", (displayNameInput as IHtmlInputElement)?.Value);

        IHtmlCollection<IElement> claimChips = doc.QuerySelectorAll(".scope-chip");
        Assert.NotEmpty(claimChips);
    }

    [Fact]
    public async Task Should_UpdateBasics_When_OnPostFormIsValid()
    {
        // Pre-create a test resource
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.IdentityResources.Add(new IdentityResource
            {
                Name = "test.update",
                DisplayName = "Original Name",
                Enabled = true
            });
            await configDb.SaveChangesAsync();
        });

        (string token, string cookie) = await GetAntiforgeryTokenAndCookieAsync("test.update");

        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("Input.DisplayName", "Updated Name"),
            new KeyValuePair<string, string>("Input.Description", "Updated description"),
            new KeyValuePair<string, string>("Input.Enabled", "true"),
            new KeyValuePair<string, string>("Input.Required", "false"),
            new KeyValuePair<string, string>("Input.Emphasize", "true"),
            new KeyValuePair<string, string>("Input.ShowInDiscoveryDocument", "true"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        });

        _client.DefaultRequestHeaders.Add("Cookie", cookie);

        HttpResponseMessage response =
            await _client.PostAsync("/Admin/IdentityResources/Edit?name=test.update&handler=Save", content);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Admin/IdentityResources/Edit", response.Headers.Location?.ToString());

        // Verify changes persisted
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            IdentityResource? resource = await configDb.IdentityResources
                .FirstOrDefaultAsync(r => r.Name == "test.update");

            Assert.NotNull(resource);
            Assert.Equal("Updated Name", resource.DisplayName);
            Assert.Equal("Updated description", resource.Description);
            Assert.True(resource.Emphasize);
        });
    }

    [Fact]
    public async Task Should_ProtectOpenIdClaim_When_OnPostAddClaim()
    {
        // Pre-create a test resource
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.IdentityResources.Add(new IdentityResource
            {
                Name = "test.openid.protection",
                Enabled = true
            });
            await configDb.SaveChangesAsync();
        });

        (string token, string cookie) = await GetAntiforgeryTokenAndCookieAsync("test.openid.protection");

        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("Claim.ClaimType", "openid"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        });

        _client.DefaultRequestHeaders.Add("Cookie", cookie);

        HttpResponseMessage response =
            await _client.PostAsync("/Admin/IdentityResources/Edit?name=test.openid.protection&handler=AddClaim",
                content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument doc = await GetDocumentAsync(response);
        string pageText = doc.DocumentElement.TextContent;
        Assert.Contains("openid", pageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("protected", pageText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_AddNonOpenIdClaim_When_OnPostAddClaim()
    {
        // Pre-create a test resource
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.IdentityResources.Add(new IdentityResource
            {
                Name = "test.add.claim",
                Enabled = true
            });
            await configDb.SaveChangesAsync();
        });

        (string token, string cookie) = await GetAntiforgeryTokenAndCookieAsync("test.add.claim");

        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("Claim.ClaimType", "email"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        });

        _client.DefaultRequestHeaders.Add("Cookie", cookie);

        HttpResponseMessage response =
            await _client.PostAsync("/Admin/IdentityResources/Edit?name=test.add.claim&handler=AddClaim", content);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        // Verify claim was added
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            IdentityResource? resource = await configDb.IdentityResources
                .Include(r => r.UserClaims)
                .FirstOrDefaultAsync(r => r.Name == "test.add.claim");

            Assert.NotNull(resource);
            Assert.Contains(resource.UserClaims, c => c.Type == "email");
        });
    }

    [Fact]
    public async Task Should_ProtectOpenIdClaim_When_OnPostRemoveClaim()
    {
        // Pre-create a test resource with openid claim
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            var resource = new IdentityResource
            {
                Name = "test.openid.removal",
                Enabled = true,
                UserClaims = new List<IdentityResourceClaim>
                {
                    new() { Type = "openid" }
                }
            };
            configDb.IdentityResources.Add(resource);
            await configDb.SaveChangesAsync();
        });

        (string token, string cookie) = await GetAntiforgeryTokenAndCookieAsync("test.openid.removal");

        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("claimType", "openid"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        });

        _client.DefaultRequestHeaders.Add("Cookie", cookie);

        HttpResponseMessage response =
            await _client.PostAsync("/Admin/IdentityResources/Edit?name=test.openid.removal&handler=RemoveClaim",
                content);

        // A refusal is reported as a rendered reason, not a 404. Reporting a guarded resource as
        // missing tells the operator the wrong thing and hides the guard behind a broken link.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument doc = await GetDocumentAsync(response);
        string pageText = doc.DocumentElement.TextContent;
        Assert.Contains("openid", pageText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("protected", pageText, StringComparison.OrdinalIgnoreCase);

        // Verify openid claim is still present
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            IdentityResource? resource = await configDb.IdentityResources
                .Include(r => r.UserClaims)
                .FirstOrDefaultAsync(r => r.Name == "test.openid.removal");

            Assert.NotNull(resource);
            Assert.Contains(resource.UserClaims, c => c.Type == "openid");
        });
    }

    [Fact]
    public async Task Should_RemoveNonOpenIdClaim_When_OnPostRemoveClaim()
    {
        // Pre-create a test resource with email and phone claims
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            var resource = new IdentityResource
            {
                Name = "test.remove.claim",
                Enabled = true,
                UserClaims = new List<IdentityResourceClaim>
                {
                    new() { Type = "email" },
                    new() { Type = "phone_number" }
                }
            };
            configDb.IdentityResources.Add(resource);
            await configDb.SaveChangesAsync();
        });

        (string token, string cookie) = await GetAntiforgeryTokenAndCookieAsync("test.remove.claim");

        var content = new FormUrlEncodedContent(new[]
        {
            new KeyValuePair<string, string>("claimType", "phone_number"),
            new KeyValuePair<string, string>("__RequestVerificationToken", token)
        });

        _client.DefaultRequestHeaders.Add("Cookie", cookie);

        HttpResponseMessage response =
            await _client.PostAsync("/Admin/IdentityResources/Edit?name=test.remove.claim&handler=RemoveClaim",
                content);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        // Verify phone_number was removed but email remains
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            IdentityResource? resource = await configDb.IdentityResources
                .Include(r => r.UserClaims)
                .FirstOrDefaultAsync(r => r.Name == "test.remove.claim");

            Assert.NotNull(resource);
            Assert.Contains(resource.UserClaims, c => c.Type == "email");
            Assert.DoesNotContain(resource.UserClaims, c => c.Type == "phone_number");
        });
    }

    [Fact]
    public async Task Should_RenderFocusableTooltipButtonWithoutTitle_When_OnGetWithLockedOpenIdSubClaim()
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            if (!await configDb.IdentityResources.AnyAsync(r => r.Name == "openid"))
            {
                configDb.IdentityResources.Add(new IdentityResource
                {
                    Name = "openid",
                    DisplayName = "Your user identifier",
                    Enabled = true,
                    NonEditable = true,
                    UserClaims = new List<IdentityResourceClaim> { new() { Type = "sub" } }
                });
                await configDb.SaveChangesAsync();
            }
        });

        using HttpResponseMessage response = await _client.GetAsync("/Admin/IdentityResources/Edit?name=openid");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument doc = await GetDocumentAsync(response);
        IElement? lockedChip = doc.QuerySelector(".scope-chip-container[data-claim-locked='true']");
        Assert.NotNull(lockedChip);

        IElement? lockButton = lockedChip!.QuerySelector("button.scope-chip-lock[type='button']");
        Assert.NotNull(lockButton);
        Assert.Null(lockButton!.GetAttribute("title"));
        Assert.False(string.IsNullOrWhiteSpace(lockButton.GetAttribute("data-tip")));
        Assert.Equal("Why sub is locked", lockButton.GetAttribute("aria-label"));
        Assert.DoesNotContain("🔒", lockButton.TextContent);

        IElement? lockIcon = lockButton.QuerySelector("svg.scope-chip-lock-icon[aria-hidden='true']");
        Assert.NotNull(lockIcon);
        Assert.Equal("0 0 24 24", lockIcon!.GetAttribute("viewBox"));
    }
}