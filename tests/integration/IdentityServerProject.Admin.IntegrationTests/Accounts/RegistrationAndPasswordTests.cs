using System.Net;
using IdentityServerProject.Email;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

public sealed class RegistrationAndPasswordTests : IDisposable
{
    private readonly AccountSite _site = new();

    public void Dispose() => _site.Dispose();

    [Fact]
    public async Task Should_SignInAndReturnToTheClient_When_NewAccountIsConfirmed()
    {
        const string email = "new@example.com";
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, email, returnUrl: "/Account/Manage?from=client");
        Assert.Contains("Check your email", browser.Text);

        await browser.SignInAsync(email);
        Assert.Contains("Invalid username or password", browser.Text);

        string link = await _site.Mailbox.NextLinkAsync(email);
        await browser.OpenAsync(link);
        Assert.False((await _site.FindAsync(email))!.EmailConfirmed); // a mail scanner opening the link changes nothing

        await browser.PressAsync("Confirm email address");
        Assert.Contains("Email address confirmed", browser.Text);
        await browser.OpenAsync(browser.Page.QuerySelector("a.btn-primary")!.GetAttribute("href")!);
        await browser.PressAsync("Sign in", ("Input.Username", email), ("Input.Password", AccountSite.Password));

        Assert.Equal("/Account/Manage?from=client", browser.Location);
        Assert.Contains(email, browser.Text);
    }

    [Fact]
    public async Task Should_AnswerInTheSameWay_When_AddressAlreadyHasAnAccount()
    {
        await _site.CreateUserAsync("taken@example.com");
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, "free@example.com");
        string answerForNew = browser.Text.Replace("free@example.com", "");
        await RegisterAsync(browser, "TAKEN@example.com");

        Assert.Equal(answerForNew, browser.Text.Replace("TAKEN@example.com", ""));
        Assert.StartsWith("Confirm", (await _site.Mailbox.NextAsync()).Subject);
        EmailMessage toOwner = await _site.Mailbox.NextAsync();
        Assert.StartsWith("You already have", toOwner.Subject);
        Assert.DoesNotContain("code=", toOwner.Body);
    }

    [Theory]
    [InlineData("free@example.com")]
    [InlineData("taken@example.com")]
    public async Task Should_ExplainWeakPasswordWithoutRevealingTheAccount(string email)
    {
        await _site.CreateUserAsync("taken@example.com");
        using Browser browser = _site.OpenBrowser();

        await RegisterAsync(browser, email, "password");

        Assert.Contains("Passwords must have at least one digit", browser.Text);
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Theory]
    [InlineData("userId=missing&code=abc")]
    [InlineData("code=!!!")]
    [InlineData("")]
    public async Task Should_OfferANewLink_When_ConfirmationLinkIsWrong(string query)
    {
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync("/Account/ConfirmEmail?" + query);
        await browser.PressAsync("Confirm email address");
        Assert.Contains("This link does not work", browser.Text);
    }

    [Fact]
    public async Task Should_ChangePasswordAndEndEverySession_When_ResetLinkIsUsed()
    {
        const string email = "forgot@example.com";
        const string newPassword = "Different456!";
        await _site.CreateUserAsync(email);
        using Browser signedIn = _site.OpenBrowser();
        await signedIn.SignInAsync(email);
        Assert.StartsWith("/Account/Manage", signedIn.Location);

        using Browser browser = _site.OpenBrowser();
        await RequestResetAsync(browser, email);
        string link = await _site.Mailbox.NextLinkAsync(email);
        await browser.OpenAsync(link);
        await browser.PressAsync("Change password", ("Input.Password", "short"), ("Input.ConfirmPassword", "short"));
        Assert.Contains("Passwords must be at least 8 characters", browser.Text);
        await browser.PressAsync("Change password", ("Input.Password", newPassword), ("Input.ConfirmPassword", newPassword));
        Assert.Contains("Password changed", browser.Text);

        await signedIn.OpenAsync("/Account/Manage");
        Assert.StartsWith("/Account/Login", signedIn.Location);

        await browser.OpenAsync(link);
        await browser.PressAsync("Change password", ("Input.Password", "Another789!"), ("Input.ConfirmPassword", "Another789!"));
        Assert.Contains("This link does not work", browser.Text);

        await browser.SignInAsync(email);
        Assert.Contains("Invalid username or password", browser.Text);
        await browser.SignInAsync(email, newPassword);
        Assert.StartsWith("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_ConfirmTheAddress_When_UnconfirmedUserResetsTheirPassword()
    {
        const string email = "unconfirmed@example.com";
        await _site.CreateUserAsync(email, isConfirmed: false);
        using Browser browser = _site.OpenBrowser();

        await RequestResetAsync(browser, email);
        await browser.OpenAsync(await _site.Mailbox.NextLinkAsync(email));
        await browser.PressAsync("Change password", ("Input.Password", "Different456!"), ("Input.ConfirmPassword", "Different456!"));

        Assert.True((await _site.FindAsync(email))!.EmailConfirmed);
    }

    [Fact]
    public async Task Should_NotConfirmTheAddress_When_ResetLinkIsForged()
    {
        string id = await _site.CreateUserAsync("victim@example.com", isConfirmed: false);
        using Browser browser = _site.OpenBrowser();
        await browser.OpenAsync($"/Account/ResetPassword?userId={id}&code=Zm9yZ2Vk");
        await browser.PressAsync("Change password", ("Input.Password", "Different456!"), ("Input.ConfirmPassword", "Different456!"));

        Assert.Contains("This link does not work", browser.Text);
        Assert.False((await _site.FindAsync("victim@example.com"))!.EmailConfirmed);
    }

    [Fact]
    public async Task Should_AnswerInTheSameWayAndSendNothing_When_ForgottenAddressIsUnknown()
    {
        await _site.CreateUserAsync("known@example.com");
        using Browser browser = _site.OpenBrowser();

        await RequestResetAsync(browser, "unknown@example.com");
        string answer = browser.Text.Replace("unknown@example.com", "");
        await RequestResetAsync(browser, "known@example.com");

        Assert.Equal(answer, browser.Text.Replace("known@example.com", ""));
        Assert.Equal("known@example.com", (await _site.Mailbox.NextAsync()).To);
        Assert.True(_site.Mailbox.IsEmpty);
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    public async Task Should_GoHome_When_ReturnUrlIsNotOurs(string returnUrl)
    {
        await _site.CreateUserAsync("user@example.com");
        using Browser browser = _site.OpenBrowser();

        await browser.SignInAsync("user@example.com", returnUrl: returnUrl);

        // The home page sends a user who is not an administrator to their account.
        Assert.Equal("/Account/Manage", browser.Location);
    }

    [Fact]
    public async Task Should_HideRegistrationAndReset_When_TheyAreOff()
    {
        using var site = new AccountSite(("Accounts:AllowRegistration", "false"), ("Email:Host", ""));
        using Browser browser = site.OpenBrowser();

        await browser.OpenAsync("/Account/Login");

        Assert.DoesNotContain("Forgot your password?", browser.Text);
        Assert.DoesNotContain("Create an account", browser.Text);
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusOfAsync("/Account/Register"));
        Assert.Equal(HttpStatusCode.NotFound, await browser.StatusOfAsync("/Account/ForgotPassword"));
    }

    [Fact]
    public void Should_RefuseToStart_When_RegistrationHasNoEmailServer()
    {
        using var site = new AccountSite(("Email:Host", ""));
        Exception error = Assert.ThrowsAny<Exception>(() => site.OpenBrowser());
        Assert.Contains("Accounts:AllowRegistration needs an email server", error.ToString());
    }

    private static async Task RegisterAsync(
        Browser browser, string email, string password = AccountSite.Password, string returnUrl = "/")
    {
        await browser.OpenAsync("/Account/Register?returnUrl=" + Uri.EscapeDataString(returnUrl));
        await browser.PressAsync("Create account",
            ("Input.Email", email), ("Input.Password", password), ("Input.ConfirmPassword", password));
    }

    private static async Task RequestResetAsync(Browser browser, string email)
    {
        await browser.OpenAsync("/Account/ForgotPassword");
        await browser.PressAsync("Send link", ("Email", email));
        Assert.Contains("Check your email", browser.Text);
    }
}
