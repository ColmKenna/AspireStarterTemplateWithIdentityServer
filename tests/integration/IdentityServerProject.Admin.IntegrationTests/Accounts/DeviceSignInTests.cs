using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text.Json;
using Duende.IdentityServer.Models;
using Microsoft.Extensions.Time.Testing;
using StandardScopes = Duende.IdentityServer.Models.IdentityResources;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>A device without a browser shows a code, and its owner approves it in a browser somewhere else.</summary>
public sealed class DeviceSignInTests : IAsyncLifetime
{
    private const string Email = "alice@example.com";
    private const string ClientId = "tv";
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly AccountSite _site;
    private string _userId = string.Empty;

    public DeviceSignInTests() => _site = new AccountSite { Clock = _clock };

    public async Task InitializeAsync()
    {
        _userId = await _site.CreateUserAsync(Email);
        await _site.AddClientAsync(DeviceClient(), new StandardScopes.OpenId(), new StandardScopes.Email());
    }

    public Task DisposeAsync()
    {
        _site.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Should_SignInTheDevice_When_ItsLinkIsOpenedAndAllowed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = _site.OpenBrowser();

        // The link asks for a sign-in first, then continues to the request.
        await browser.OpenAsync(code.LinkWithCode);
        Assert.StartsWith("/Account/Login", browser.Location);
        await browser.PressAsync("Sign in", ("Input.Username", Email), ("Input.Password", AccountSite.Password));

        Assert.Equal("Connect Living room TV?", Heading(browser));
        Assert.Contains(code.UserCode, browser.Text);
        Assert.Contains(Email, browser.Text);
        Assert.Equal(
            ["Your user identifier", "Your email address", "Stay signed in"],
            browser.Page.QuerySelectorAll("li").Select(item => item.TextContent));

        await browser.PressAsync("Allow");

        Assert.Equal("Device connected", Heading(browser));
        (HttpStatusCode status, JsonElement tokens) = await RequestTokensAsync(device, code);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(_userId, new JwtSecurityToken(tokens.GetProperty("id_token").GetString()).Subject);
        Assert.False(string.IsNullOrEmpty(tokens.GetProperty("refresh_token").GetString()));
    }

    [Fact]
    public async Task Should_FindTheRequest_When_TheCodeIsTypedInGroups()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync(code.Link);
        Assert.Equal("Connect a device", Heading(browser));
        await browser.PressAsync("Continue", ("userCode", $" {code.UserCode[..3]}-{code.UserCode[3..6]} {code.UserCode[6..]}"));

        Assert.Equal("Connect Living room TV?", Heading(browser));
    }

    [Fact]
    public async Task Should_RefuseTheDevice_When_Denied()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();
        await browser.OpenAsync(code.LinkWithCode);

        await browser.PressAsync("Deny");

        Assert.Equal("Device not connected", Heading(browser));
        await AssertTokensAreRefusedAsync(device, code, "access_denied");
    }

    [Fact]
    public async Task Should_LeaveTheDeviceWaiting_When_TheRequestIsOnlyViewed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync(code.LinkWithCode);

        await AssertTokensAreRefusedAsync(device, code, "authorization_pending");
    }

    [Fact]
    public async Task Should_AskForTheCodeAgain_When_ItIsUnknown()
    {
        using Browser browser = await OpenSignedInBrowserAsync();

        await browser.OpenAsync("/device?userCode=not-a-code");

        AssertCodeWasNotAccepted(browser);
    }

    [Fact]
    public async Task Should_KeepTheFirstAnswer_When_TheCodeIsAnsweredTwice()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser first = await OpenSignedInBrowserAsync();
        using Browser second = await OpenSignedInBrowserAsync();
        await first.OpenAsync(code.LinkWithCode);
        await second.OpenAsync(code.LinkWithCode);
        await first.PressAsync("Deny");

        await second.PressAsync("Allow");

        AssertCodeWasNotAccepted(second);
        await AssertTokensAreRefusedAsync(device, code, "access_denied");
    }

    [Fact]
    public async Task Should_AskForTheCodeAgain_When_ItExpiresBeforeItIsAllowed()
    {
        using HttpClient device = _site.CreateClient();
        DeviceCode code = await RequestCodeAsync(device);
        using Browser browser = await OpenSignedInBrowserAsync();
        await browser.OpenAsync(code.LinkWithCode);
        _clock.Advance(TimeSpan.FromSeconds(code.ExpiresIn + 1));

        await browser.PressAsync("Allow");

        AssertCodeWasNotAccepted(browser);
    }

    private static Client DeviceClient() => new()
    {
        ClientId = ClientId,
        ClientName = "Living room TV",
        AllowedGrantTypes = GrantTypes.DeviceFlow,
        RequireClientSecret = false,
        AllowOfflineAccess = true,
        AllowedScopes = { "openid", "email" }
    };

    private static string? Heading(Browser browser) => browser.Page.QuerySelector("h1")?.TextContent;

    private static void AssertCodeWasNotAccepted(Browser browser)
    {
        Assert.Equal("Connect a device", Heading(browser));
        Assert.Contains("That code did not work", browser.Page.QuerySelector("[role=alert]")?.TextContent);
    }

    private async Task<Browser> OpenSignedInBrowserAsync()
    {
        Browser browser = _site.OpenBrowser();
        await browser.SignInAsync(Email);
        return browser;
    }

    private static async Task<DeviceCode> RequestCodeAsync(HttpClient device)
    {
        (HttpStatusCode status, JsonElement body) = await PostAsync(device, "/connect/deviceauthorization",
            ("client_id", ClientId), ("scope", "openid email offline_access"));
        Assert.Equal(HttpStatusCode.OK, status);
        return new DeviceCode(
            body.GetProperty("device_code").GetString()!,
            body.GetProperty("user_code").GetString()!,
            body.GetProperty("verification_uri").GetString()!,
            body.GetProperty("verification_uri_complete").GetString()!,
            body.GetProperty("expires_in").GetInt32());
    }

    private static Task<(HttpStatusCode Status, JsonElement Body)> RequestTokensAsync(HttpClient device, DeviceCode code) =>
        PostAsync(device, "/connect/token",
            ("grant_type", GrantType.DeviceFlow), ("client_id", ClientId), ("device_code", code.Secret));

    private static async Task AssertTokensAreRefusedAsync(HttpClient device, DeviceCode code, string expectedError)
    {
        (HttpStatusCode status, JsonElement body) = await RequestTokensAsync(device, code);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expectedError, body.GetProperty("error").GetString());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(
        HttpClient device, string path, params (string Name, string Value)[] values)
    {
        using var content = new FormUrlEncodedContent(values.Select(value => KeyValuePair.Create(value.Name, value.Value)));
        using HttpResponseMessage response = await device.PostAsync(path, content);
        Assert.True(
            response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"{path} returned {(int)response.StatusCode}.");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (response.StatusCode, body.RootElement.Clone());
    }

    private sealed record DeviceCode(string Secret, string UserCode, string Link, string LinkWithCode, int ExpiresIn);
}
