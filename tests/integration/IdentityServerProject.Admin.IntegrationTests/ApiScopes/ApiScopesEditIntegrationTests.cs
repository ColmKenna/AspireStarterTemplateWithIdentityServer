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

namespace IdentityServerProject.Admin.IntegrationTests.ApiScopes;

/// <summary>
///     Full HTTP pipeline tests for /Admin/ApiScopes/Edit (WI-24), covering the two Scenario
///     Review points agreed at plan approval: Name field immutability and claim add/remove.
///     Uses a real (SQLite in-memory) database via <see cref="AdminWebFactory" /> so the
///     redirect/model-binding/antiforgery pipeline is exercised end to end.
/// </summary>
public class ApiScopesEditIntegrationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>
{
    private HttpClient CreateClient(bool allowAutoRedirect = true)
    {
        return fixture.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = allowAutoRedirect
        });

    }

    private static async Task SeedApiScopeAsync(AdminWebFactory factory, ApiScope scope)
    {
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            configDb.ApiScopes.Add(scope);
            await configDb.SaveChangesAsync();
        });
    }

    // ---------- Name field immutability ----------

    [Fact]
    public async Task Should_RenderNameInputDisabled_When_GetWithExistingScope()
    {
        var factory = fixture;
        using HttpClient client = CreateClient();
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(factory, new ApiScope { Name = name, DisplayName = "Display" });

        using HttpResponseMessage response = await client.GetAsync($"/Admin/ApiScopes/Edit?name={name}");
        IDocument document = await GetDocumentAsync(response);

        var nameInput = document.QuerySelector("#scope-name") as IHtmlInputElement;
        Assert.NotNull(nameInput);
        Assert.True(nameInput!.IsDisabled);
        Assert.Equal(name, nameInput.Value);
    }

    [Fact]
    public async Task Should_Return404_When_GetWithUnknownScopeName()
    {
        using HttpClient client = CreateClient();

        using HttpResponseMessage response = await client.GetAsync($"/Admin/ApiScopes/Edit?name={Guid.NewGuid():N}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Should_UpdateDisplayNameAndDescription_When_PostSaveWithValidInput()
    {
        var factory = fixture;
        using HttpClient client = CreateClient(false);
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(factory, new ApiScope { Name = name, DisplayName = "Old", Description = "Old desc" });

        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(client, $"/Admin/ApiScopes/Edit?name={name}");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Admin/ApiScopes/Edit?name={name}&handler=Save");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.DisplayName"] = "New Display",
            ["Input.Description"] = "New Desc",
            ["Input.Enabled"] = "false",
            ["Input.Required"] = "true",
            ["Input.Emphasize"] = "true",
            ["Input.ShowInDiscoveryDocument"] = "false"
        });

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope scope = await configDb.ApiScopes.SingleAsync(s => s.Name == name);
            Assert.Equal("New Display", scope.DisplayName);
            Assert.Equal("New Desc", scope.Description);
            Assert.False(scope.Enabled);
            Assert.True(scope.Required);
            Assert.True(scope.Emphasize);
            Assert.False(scope.ShowInDiscoveryDocument);
        });
    }

    [Fact]
    public async Task Should_UpdateOnlyTheScopeNamedInTheUrlAndLeaveOtherScopeUntouched_When_PostSaveWithSpoofedNameFieldInBody()
    {
        var factory = fixture;
        using HttpClient client = CreateClient(false);
        string tag = Guid.NewGuid().ToString("N");
        string targetName = $"{tag}-target";
        string otherName = $"{tag}-other";
        await SeedApiScopeAsync(factory, new ApiScope { Name = targetName, DisplayName = "Target Old" });
        await SeedApiScopeAsync(factory, new ApiScope { Name = otherName, DisplayName = "Other Old" });

        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(client, $"/Admin/ApiScopes/Edit?name={targetName}");

        // The URL identifies targetName; a malicious/tampered body tries to redirect the
        // update onto otherName via a spoofed "name" field. Name binds from the query
        // string only ([FromQuery]), so this must have no effect.
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Admin/ApiScopes/Edit?name={targetName}&handler=Save");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["name"] = otherName,
            ["Input.DisplayName"] = "Hijacked"
        });

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains($"name={targetName}", response.Headers.Location!.OriginalString);
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext configDb = sp.GetRequiredService<ConfigurationDbContext>();
            ApiScope target = await configDb.ApiScopes.SingleAsync(s => s.Name == targetName);
            ApiScope other = await configDb.ApiScopes.SingleAsync(s => s.Name == otherName);
            Assert.Equal("Hijacked", target.DisplayName);
            Assert.Equal("Other Old", other.DisplayName);
        });
    }

    [Fact]
    public async Task Should_Return404_When_PostSaveWithMissingScope()
    {
        var factory = fixture;
        using HttpClient client = CreateClient(false);
        string tag = Guid.NewGuid().ToString("N");
        string existingName = $"{tag}-existing";
        string missingName = $"{tag}-missing";
        await SeedApiScopeAsync(factory, new ApiScope { Name = existingName });

        // The editor GET for a non-existent name 404s too, so the antiforgery token/cookie is
        // pulled from a real scope's editor page instead (tokens aren't tied to route data).
        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(client, $"/Admin/ApiScopes/Edit?name={existingName}");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Admin/ApiScopes/Edit?name={missingName}&handler=Save");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token
        });

        using HttpResponseMessage response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---------- Claim management ----------

    [Fact]
    public async Task Should_RenderClaimChips_When_GetWithScopeWithClaims()
    {
        var factory = fixture;
        using HttpClient client = CreateClient();
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(factory,
            new ApiScope { Name = name, UserClaims = new List<ApiScopeClaim> { new() { Type = "email" } } });

        using HttpResponseMessage response = await client.GetAsync($"/Admin/ApiScopes/Edit?name={name}");
        IDocument document = await GetDocumentAsync(response);

        IElement? chip = document.QuerySelector(".scope-chip");
        Assert.NotNull(chip);
        Assert.Equal("email", chip!.TextContent.Trim());
    }

    [Fact]
    public async Task Should_PersistAndRenderOnReload_When_PostAddClaimWithNewClaimType()
    {
        var factory = fixture;
        using HttpClient client = CreateClient();
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(factory, new ApiScope { Name = name });

        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(client, $"/Admin/ApiScopes/Edit?name={name}");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Admin/ApiScopes/Edit?name={name}&handler=AddClaim");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Claim.ClaimType"] = "sub"
        });

        using HttpResponseMessage response = await client.SendAsync(request);
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IElement? chip = document.QuerySelector(".scope-chip");
        Assert.NotNull(chip);
        Assert.Equal("sub", chip!.TextContent.Trim());
    }

    [Fact]
    public async Task Should_RemoveAndReflectOnReload_When_PostRemoveClaimWithExistingClaimType()
    {
        var factory = fixture;
        using HttpClient client = CreateClient();
        string tag = Guid.NewGuid().ToString("N");
        string name = $"{tag}-scope";
        await SeedApiScopeAsync(factory,
            new ApiScope { Name = name, UserClaims = new List<ApiScopeClaim> { new() { Type = "sub" } } });

        (string token, string cookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(client, $"/Admin/ApiScopes/Edit?name={name}");

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/Admin/ApiScopes/Edit?name={name}&handler=RemoveClaim");
        request.Headers.Add("Cookie", cookie);
        request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["claimType"] = "sub"
        });

        using HttpResponseMessage response = await client.SendAsync(request);
        IDocument document = await GetDocumentAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(document.QuerySelector(".scope-chip"));
        Assert.NotNull(document.QuerySelector(".empty-state"));
    }
}