using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Mappers;
using Duende.IdentityServer.Models;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Data;
using IdentityServerProject.Email;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace IdentityServerProject.Admin.IntegrationTests.Accounts;

/// <summary>
///     The identity host with its real sign-in cookies, a mailbox that tests can read, and an external
///     provider that signs in whoever <see cref="ExternalUser" /> describes.
/// </summary>
public sealed class AccountSite : IDisposable
{
    public const string Password = "Password123!";
    public const string Provider = "contoso";

    private readonly AdminWebFactory _root = new();
    private readonly WebApplicationFactory<Program> _factory;

    public AccountSite(params (string Key, string Value)[] settings)
    {
        _factory = _root.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Email:Host", "smtp.example.com");
            builder.UseSetting("Email:FromAddress", "accounts@example.com");
            builder.UseSetting("Accounts:AllowRegistration", "true");
            foreach ((string key, string value) in settings)
                builder.UseSetting(key, value);

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<IEmailTransport>(Mailbox);
                services.AddSingleton(this);
                services.AddSingleton(Clock);
                services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = IdentityConstants.ApplicationScheme;
                        options.DefaultChallengeScheme = IdentityConstants.ApplicationScheme;
                    })
                    .AddScheme<AuthenticationSchemeOptions, ExternalProviderHandler>(Provider, "Contoso", _ => { });
            });
        });
    }

    public Mailbox Mailbox { get; } = new();

    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>The claims the provider returns, or null when the user cancels there.</summary>
    public Claim[]? ExternalUser { get; set; }

    public Browser OpenBrowser() => new(CreateClient());

    /// <summary>For calls that an application makes itself, without a browser.</summary>
    public HttpClient CreateClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    public async Task AddClientAsync(Client client, params IdentityResource[] identityResources)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        ConfigurationDbContext configuration = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
        configuration.IdentityResources.AddRange(identityResources.Select(resource => resource.ToEntity()));
        configuration.Clients.Add(client.ToEntity());
        await configuration.SaveChangesAsync();
    }

    public async Task<T> WithUsersAsync<T>(Func<UserManager<ApplicationUser>, Task<T>> action)
    {
        await using AsyncServiceScope scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>());
    }

    public Task<ApplicationUser?> FindAsync(string email) => WithUsersAsync(users => users.FindByEmailAsync(email));

    public Task<string> CreateUserAsync(string email, bool isConfirmed = true) => WithUsersAsync(async users =>
    {
        var user = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = isConfirmed };
        Assert.True((await users.CreateAsync(user, Password)).Succeeded);
        return user.Id;
    });

    public void Dispose()
    {
        _factory.Dispose();
        _root.Dispose();
    }

    private sealed class ExternalProviderHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        AccountSite site) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());

        protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            if (site.ExternalUser is not null)
                await Context.SignInAsync(
                    IdentityConstants.ExternalScheme,
                    new ClaimsPrincipal(new ClaimsIdentity(site.ExternalUser, Scheme.Name)),
                    properties);
            Response.Redirect(properties.RedirectUri!);
        }
    }
}

public sealed partial class Mailbox : IEmailTransport
{
    private readonly Channel<EmailMessage> _messages = Channel.CreateUnbounded<EmailMessage>();

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken) =>
        _messages.Writer.WriteAsync(message, cancellationToken).AsTask();

    public async Task<EmailMessage> NextAsync() =>
        await _messages.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

    /// <summary>Reads the next email and returns the path and query of its last link.</summary>
    public async Task<string> NextLinkAsync(string expectedRecipient)
    {
        EmailMessage message = await NextAsync();
        Assert.Equal(expectedRecipient, message.To);
        var link = new Uri(Link().Matches(message.Body)[^1].Value);
        Assert.Equal("https://localhost", link.GetLeftPart(UriPartial.Authority));
        return link.PathAndQuery;
    }

    public bool IsEmpty => !_messages.Reader.TryPeek(out _);

    [GeneratedRegex(@"https://\S+")]
    private static partial Regex Link();
}

/// <summary>Opens pages and submits their forms, keeping cookies as a browser does.</summary>
public sealed class Browser(HttpClient client) : IDisposable
{
    private string _path = "/";

    public IDocument Page { get; private set; } = null!;
    public string Text => Page.Body!.TextContent;

    /// <summary>The path and query of the current page, after redirects.</summary>
    public string Location => _path;

    public Task OpenAsync(string path) => SendAsync(new HttpRequestMessage(HttpMethod.Get, path));

    public async Task<System.Net.HttpStatusCode> StatusOfAsync(string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        return response.StatusCode;
    }

    /// <summary>Clears the checkbox whose label starts with this text.</summary>
    public void Clear(string labelText)
    {
        IHtmlInputElement checkbox = Page.QuerySelectorAll("label")
            .Single(label => label.TextContent.Trim().StartsWith(labelText, StringComparison.Ordinal))
            .QuerySelector<IHtmlInputElement>("input[type=checkbox]")!;
        Assert.True(checkbox.IsChecked && !checkbox.IsDisabled);
        checkbox.IsChecked = false;
    }

    /// <summary>Fills in the form that holds the button with this text, then presses the button.</summary>
    public Task PressAsync(string buttonText, params (string Name, string Value)[] inputs)
    {
        IHtmlButtonElement button = Page.QuerySelectorAll<IHtmlButtonElement>("button")
            .First(candidate => candidate.TextContent.Trim().StartsWith(buttonText, StringComparison.Ordinal));
        IHtmlFormElement form = button.Form!;

        List<KeyValuePair<string, string>> values = form.QuerySelectorAll<IHtmlInputElement>("input[name]")
            .Where(input => !input.IsDisabled && (input.Type != "checkbox" || input.IsChecked))
            .Select(input => KeyValuePair.Create(input.Name!, input.Value))
            .ToList();
        foreach ((string name, string value) in inputs)
        {
            Assert.Equal(1, values.RemoveAll(input => input.Key == name));
            values.Add(KeyValuePair.Create(name, value));
        }

        if (!string.IsNullOrEmpty(button.Name))
            values.Add(KeyValuePair.Create(button.Name, button.Value));

        string action = button.GetAttribute("formaction") ?? form.GetAttribute("action") ?? _path;
        if (form.Method == "get")
            return OpenAsync(QueryHelpers.AddQueryString(action.Split('?')[0], values!));

        return SendAsync(new HttpRequestMessage(HttpMethod.Post, action.Length == 0 ? _path : action)
        {
            Content = new FormUrlEncodedContent(values)
        });
    }

    /// <summary>Posts values the page offers no form for, with the page's antiforgery token.</summary>
    public Task PostAsync(string path, params (string Name, string Value)[] inputs)
    {
        const string tokenName = "__RequestVerificationToken";
        string token = Page.QuerySelector<IHtmlInputElement>($"input[name={tokenName}]")!.Value;
        return SendAsync(new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(inputs.Append((tokenName, token))
                .Select(input => KeyValuePair.Create(input.Item1, input.Item2)))
        });
    }

    public async Task SignInAsync(string email, string password = AccountSite.Password, string? returnUrl = "/Account/Manage")
    {
        await OpenAsync($"/Account/Login?returnUrl={Uri.EscapeDataString(returnUrl ?? string.Empty)}");
        await PressAsync("Sign in", ("Input.Username", email), ("Input.Password", password));
    }

    private async Task SendAsync(HttpRequestMessage first)
    {
        var current = new Uri(client.BaseAddress!, first.RequestUri!);
        HttpResponseMessage response;
        using (first)
            response = await client.SendAsync(first);

        for (int redirects = 0; redirects < 10; redirects++)
        {
            using (response)
            {
                if (response.Headers.Location is null)
                {
                    Assert.True(response.IsSuccessStatusCode, $"{current.PathAndQuery} returned {(int)response.StatusCode}.");
                    _path = current.PathAndQuery;
                    Page = await HtmlTestHelpers.GetDocumentAsync(response);
                    return;
                }

                current = new Uri(current, response.Headers.Location);
            }

            Assert.Equal("localhost", current.Host);
            response = await client.GetAsync(current);
        }

        response.Dispose();
        Assert.Fail("Too many redirects.");
    }

    public void Dispose() => client.Dispose();
}
