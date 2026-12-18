using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

public class FormAccessibilityIntegrationTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private AdminWebFactory CreateFactory()
    {
        var factory = new AdminWebFactory();
        _disposables.Add(factory);
        return factory;
    }

    private static async Task<IDocument> GetDocumentAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return await context.OpenAsync(req => req.Content(content));
    }

    private static async Task<(string Token, string? Cookie)> GetAntiForgeryAsync(HttpClient client, string url)
    {
        HttpResponseMessage response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        var tokenInput = document.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);

        string? cookie = response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies)
            ? cookies.FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal))
            : null;

        return (tokenInput!.Value, cookie);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient client,
        string url,
        string token,
        string? cookie,
        Dictionary<string, string> fields)
    {
        fields["__RequestVerificationToken"] = token;
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(fields)
        };
        if (!string.IsNullOrEmpty(cookie))
            request.Headers.Add("Cookie", cookie);
        return await client.SendAsync(request);
    }

    private static void AssertInvalidControlHasValidErrorLink(IDocument document, string selector)
    {
        IElement? control = document.QuerySelector(selector);
        Assert.NotNull(control);
        Assert.Equal("true", control!.GetAttribute("aria-invalid"));

        string? describedBy = control.GetAttribute("aria-describedby");
        Assert.False(string.IsNullOrWhiteSpace(describedBy), $"Expected aria-describedby on {selector}.");

        string[] ids = describedBy!.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(ids);
        foreach (string id in ids)
        {
            Assert.NotNull(document.GetElementById(id));
        }

        Assert.Contains(ids, id =>
        {
            IElement? el = document.GetElementById(id);
            return el is not null && !string.IsNullOrWhiteSpace(el.TextContent);
        });
    }

    private static void AssertAllFieldsetsHaveLegends(IDocument document)
    {
        IHtmlCollection<IElement> fieldsets = document.QuerySelectorAll("fieldset");
        Assert.NotEmpty(fieldsets);
        foreach (IElement fieldset in fieldsets)
        {
            IElement? legend = fieldset.Children.FirstOrDefault(c => c.TagName.Equals("LEGEND", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(legend);
            Assert.False(string.IsNullOrWhiteSpace(legend!.TextContent));
        }
    }

    [Fact]
    public async Task Login_InvalidPost_SetsAriaInvalidAndLinksToErrorSpans()
    {
        AdminWebFactory factory = CreateFactory();
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Account/Login");

        HttpResponseMessage response = await PostFormAsync(client, "/Account/Login", token, cookie, new Dictionary<string, string>
        {
            ["Input.Username"] = "",
            ["Input.Password"] = ""
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        AssertInvalidControlHasValidErrorLink(document, "input[name='Input.Username']");
        AssertInvalidControlHasValidErrorLink(document, "input[name='Input.Password']");
    }

    [Fact]
    public async Task ClientsCreate_HasUriFieldsetsCheckboxFieldset_AndInvalidPostSetsAriaInvalid()
    {
        AdminWebFactory factory = CreateFactory();
        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Create");

        // Verify GET markup: URI sections use fieldset/legend with zero orphaned labels, and all fieldsets have legends.
        HttpResponseMessage getResponse = await client.GetAsync("/Admin/Clients/Create");
        IDocument getDoc = await GetDocumentAsync(getResponse);
        AssertAllFieldsetsHaveLegends(getDoc);

        // No orphaned <label> elements (every label either has a `for` attribute or wraps a form control).
        foreach (IElement label in getDoc.QuerySelectorAll("label"))
        {
            bool hasFor = !string.IsNullOrWhiteSpace(label.GetAttribute("for"));
            bool wrapsControl = label.QuerySelector("input, select, textarea") is not null;
            Assert.True(hasFor || wrapsControl, $"Found orphaned label: {label.OuterHtml}");
        }

        // Verify POST with invalid fields sets aria-invalid and links to inline error spans.
        HttpResponseMessage postResponse = await PostFormAsync(client, "/Admin/Clients/Create", token, cookie, new Dictionary<string, string>
        {
            ["Input.ClientId"] = "",
            ["Input.ClientName"] = "",
            ["Input.Description"] = new string('x', 2000)
        });

        Assert.Equal(HttpStatusCode.OK, postResponse.StatusCode);
        IDocument postDoc = await GetDocumentAsync(postResponse);

        AssertInvalidControlHasValidErrorLink(postDoc, "input[name='Input.ClientId']");
        AssertInvalidControlHasValidErrorLink(postDoc, "input[name='Input.ClientName']");
    }

    [Fact]
    public async Task ClientsAuthentication_AndTokenSettings_HaveFieldsetLegends_AndInvalidPostSetsAriaInvalid()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = "a11y-client",
                ClientName = "A11y Client",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Clients/Authentication
        (string authToken, string? authCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Authentication/a11y-client");
        HttpResponseMessage authGet = await client.GetAsync("/Admin/Clients/Authentication/a11y-client");
        IDocument authDoc = await GetDocumentAsync(authGet);
        AssertAllFieldsetsHaveLegends(authDoc);

        HttpResponseMessage authPost = await PostFormAsync(client, "/Admin/Clients/Authentication/a11y-client", authToken, authCookie, new Dictionary<string, string>
        {
            ["Input.FrontChannelLogoutUri"] = "not-a-uri"
        });
        Assert.Equal(HttpStatusCode.OK, authPost.StatusCode);
        IDocument authPostDoc = await GetDocumentAsync(authPost);
        AssertInvalidControlHasValidErrorLink(authPostDoc, "input[name='Input.FrontChannelLogoutUri']");

        // Clients/TokenSettings
        (string tokToken, string? tokCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/TokenSettings/a11y-client");
        HttpResponseMessage tokGet = await client.GetAsync("/Admin/Clients/TokenSettings/a11y-client");
        IDocument tokDoc = await GetDocumentAsync(tokGet);
        AssertAllFieldsetsHaveLegends(tokDoc);

        HttpResponseMessage tokPost = await PostFormAsync(client, "/Admin/Clients/TokenSettings/a11y-client", tokToken, tokCookie, new Dictionary<string, string>
        {
            ["Input.AccessTokenLifetime"] = "10",
            ["Input.IdentityTokenLifetime"] = "10"
        });
        Assert.Equal(HttpStatusCode.OK, tokPost.StatusCode);
        IDocument tokPostDoc = await GetDocumentAsync(tokPost);
        AssertInvalidControlHasValidErrorLink(tokPostDoc, "input[name='Input.AccessTokenLifetime']");
        AssertInvalidControlHasValidErrorLink(tokPostDoc, "input[name='Input.IdentityTokenLifetime']");
    }

    [Fact]
    public async Task ApiScopesEdit_AndIdentityResources_HaveFieldsetLegends_AndInvalidPostSetsAriaInvalid()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.ApiScopes.Add(new ApiScope
            {
                Name = "a11y.scope",
                DisplayName = "A11y Scope",
                Enabled = true
            });
            db.IdentityResources.Add(new IdentityResource
            {
                Name = "a11y.resource",
                DisplayName = "A11y Resource",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // ApiScopes/Edit
        (string scopeToken, string? scopeCookie) = await GetAntiForgeryAsync(client, "/Admin/ApiScopes/Edit?name=a11y.scope");
        IDocument scopeDoc = await GetDocumentAsync(await client.GetAsync("/Admin/ApiScopes/Edit?name=a11y.scope"));
        AssertAllFieldsetsHaveLegends(scopeDoc);

        HttpResponseMessage scopePost = await PostFormAsync(client, "/Admin/ApiScopes/Edit?handler=Save&name=a11y.scope", scopeToken, scopeCookie, new Dictionary<string, string>
        {
            ["Input.DisplayName"] = new string('a', 500)
        });
        Assert.Equal(HttpStatusCode.OK, scopePost.StatusCode);
        IDocument scopePostDoc = await GetDocumentAsync(scopePost);
        AssertInvalidControlHasValidErrorLink(scopePostDoc, "input[name='Input.DisplayName']");

        // IdentityResources/Create
        (string createToken, string? createCookie) = await GetAntiForgeryAsync(client, "/Admin/IdentityResources/Create");
        IDocument createDoc = await GetDocumentAsync(await client.GetAsync("/Admin/IdentityResources/Create"));
        AssertAllFieldsetsHaveLegends(createDoc);

        HttpResponseMessage createPost = await PostFormAsync(client, "/Admin/IdentityResources/Create", createToken, createCookie, new Dictionary<string, string>
        {
            ["Input.Name"] = ""
        });
        Assert.Equal(HttpStatusCode.OK, createPost.StatusCode);
        IDocument createPostDoc = await GetDocumentAsync(createPost);
        AssertInvalidControlHasValidErrorLink(createPostDoc, "input[name='Input.Name']");

        // IdentityResources/Edit (3 fieldsets: outer details, resource flags, add claim)
        (string editToken, string? editCookie) = await GetAntiForgeryAsync(client, "/Admin/IdentityResources/Edit?name=a11y.resource");
        IDocument editDoc = await GetDocumentAsync(await client.GetAsync("/Admin/IdentityResources/Edit?name=a11y.resource"));
        Assert.Equal(3, editDoc.QuerySelectorAll("fieldset").Length);
        AssertAllFieldsetsHaveLegends(editDoc);

        HttpResponseMessage editPost = await PostFormAsync(client, "/Admin/IdentityResources/Edit?handler=Save&name=a11y.resource", editToken, editCookie, new Dictionary<string, string>
        {
            ["Input.DisplayName"] = new string('b', 500)
        });
        Assert.Equal(HttpStatusCode.OK, editPost.StatusCode);
        IDocument editPostDoc = await GetDocumentAsync(editPost);
        AssertInvalidControlHasValidErrorLink(editPostDoc, "input[name='Input.DisplayName']");
    }

    [Fact]
    public async Task UsersDetails_RendersVisibleLabelsForClaimAndDeleteInputs_AndInlineDeleteErrorContainer()
    {
        AdminWebFactory baseFactory = CreateFactory();
        var mockUserService = new Mock<IUserDetailsService>();
        mockUserService.Setup(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new UserDetailsModel
            {
                Id = "user-1",
                UserName = "jane.doe",
                Email = "jane.doe@example.com",
                FullName = "Jane Doe",
                AssignedRoles = [],
                AllRoles = ["Support"],
                Claims = []
            });

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton(mockUserService.Object)));
        _disposables.Add(factory);

        HttpClient client = factory.CreateClient();
        HttpResponseMessage response = await client.GetAsync("/Admin/Users/Details?id=user-1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument doc = await GetDocumentAsync(response);

        IElement? claimTypeLabel = doc.QuerySelector("label[for='claimTypeInput']");
        IElement? claimValueLabel = doc.QuerySelector("label[for='claimValueInput']");
        IElement? deleteLabel = doc.QuerySelector("label[for='deleteConfirmInput']");
        IElement? deleteError = doc.QuerySelector("#delete-confirm-error[role='alert']");

        Assert.NotNull(claimTypeLabel);
        Assert.DoesNotContain("visually-hidden", claimTypeLabel!.ClassList);
        Assert.NotNull(doc.QuerySelector("input#claimTypeInput[name='claimType']"));

        Assert.NotNull(claimValueLabel);
        Assert.DoesNotContain("visually-hidden", claimValueLabel!.ClassList);
        Assert.NotNull(doc.QuerySelector("input#claimValueInput[name='claimValue']"));

        Assert.NotNull(deleteLabel);
        Assert.DoesNotContain("visually-hidden", deleteLabel!.ClassList);
        Assert.NotNull(deleteError);
    }
}
