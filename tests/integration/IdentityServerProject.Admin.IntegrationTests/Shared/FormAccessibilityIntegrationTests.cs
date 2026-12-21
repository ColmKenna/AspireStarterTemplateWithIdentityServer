using Microsoft.EntityFrameworkCore;
using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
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

public class FormAccessibilityIntegrationTests(AdminWebFactory fixture) : IClassFixture<AdminWebFactory>, IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private AdminWebFactory CreateFactory()
    {
        var factory = fixture;
        return factory;
    }

    private static async Task<(string Token, string? Cookie)> GetAntiForgeryAsync(HttpClient client, string url)
    {
        using HttpResponseMessage response = await client.GetAsync(url);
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
    public async Task Should_SetAriaInvalidAndLinkToErrorSpans_When_LoginInvalidPost()
    {
        AdminWebFactory factory = CreateFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Account/Login");

        using HttpResponseMessage response = await PostFormAsync(client, "/Account/Login", token, cookie, new Dictionary<string, string>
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
    public async Task Should_RenderFieldsetsAndMarkInvalidInputs_When_ClientsCreateValidationFails()
    {
        AdminWebFactory factory = CreateFactory();
        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Create");

        // Verify GET markup: URI sections use fieldset/legend with zero orphaned labels, and all fieldsets have legends.
        using HttpResponseMessage getResponse = await client.GetAsync("/Admin/Clients/Create");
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
        using HttpResponseMessage postResponse = await PostFormAsync(client, "/Admin/Clients/Create", token, cookie, new Dictionary<string, string>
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
    public async Task Should_RenderFieldsetLegendsAndMarkInvalidInputs_When_AuthenticationOrTokenSettingsValidationFails()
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

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Clients/Authentication
        (string authToken, string? authCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Authentication/a11y-client");
        using HttpResponseMessage authGet = await client.GetAsync("/Admin/Clients/Authentication/a11y-client");
        IDocument authDoc = await GetDocumentAsync(authGet);
        AssertAllFieldsetsHaveLegends(authDoc);

        using HttpResponseMessage authPost = await PostFormAsync(client, "/Admin/Clients/Authentication/a11y-client", authToken, authCookie, new Dictionary<string, string>
        {
            ["Input.FrontChannelLogoutUri"] = "not-a-uri"
        });
        Assert.Equal(HttpStatusCode.OK, authPost.StatusCode);
        IDocument authPostDoc = await GetDocumentAsync(authPost);
        AssertInvalidControlHasValidErrorLink(authPostDoc, "input[name='Input.FrontChannelLogoutUri']");

        // Clients/TokenSettings
        (string tokToken, string? tokCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/TokenSettings/a11y-client");
        using HttpResponseMessage tokGet = await client.GetAsync("/Admin/Clients/TokenSettings/a11y-client");
        IDocument tokDoc = await GetDocumentAsync(tokGet);
        AssertAllFieldsetsHaveLegends(tokDoc);

        using HttpResponseMessage tokPost = await PostFormAsync(client, "/Admin/Clients/TokenSettings/a11y-client", tokToken, tokCookie, new Dictionary<string, string>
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
    public async Task Should_RenderFieldsetLegendsAndMarkInvalidInputs_When_ApiScopeOrIdentityResourceValidationFails()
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

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // ApiScopes/Edit
        (string scopeToken, string? scopeCookie) = await GetAntiForgeryAsync(client, "/Admin/ApiScopes/Edit?name=a11y.scope");
        IDocument scopeDoc = await GetDocumentAsync(await client.GetAsync("/Admin/ApiScopes/Edit?name=a11y.scope"));
        AssertAllFieldsetsHaveLegends(scopeDoc);

        using HttpResponseMessage scopePost = await PostFormAsync(client, "/Admin/ApiScopes/Edit?handler=Save&name=a11y.scope", scopeToken, scopeCookie, new Dictionary<string, string>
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

        using HttpResponseMessage createPost = await PostFormAsync(client, "/Admin/IdentityResources/Create", createToken, createCookie, new Dictionary<string, string>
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

        using HttpResponseMessage editPost = await PostFormAsync(client, "/Admin/IdentityResources/Edit?handler=Save&name=a11y.resource", editToken, editCookie, new Dictionary<string, string>
        {
            ["Input.DisplayName"] = new string('b', 500)
        });
        Assert.Equal(HttpStatusCode.OK, editPost.StatusCode);
        IDocument editPostDoc = await GetDocumentAsync(editPost);
        AssertInvalidControlHasValidErrorLink(editPostDoc, "input[name='Input.DisplayName']");
    }

    [Fact]
    public async Task Should_RenderVisibleLabelsForClaimAndDeleteInputsAndInlineDeleteErrorContainer_When_UsersDetails()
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

        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage response = await client.GetAsync("/Admin/Users/Details?id=user-1");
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

    private async Task EnsureFormDataAsync()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            if (await db.Clients.AnyAsync(c => c.ClientId == "forms-a11y-client")) return;
            db.Clients.Add(new Client
            {
                ClientId = "forms-a11y-client",
                ClientName = "Forms A11y Client",
                Enabled = true
            });
            db.ApiResources.Add(new ApiResource
            {
                Name = "forms.a11y.api",
                DisplayName = "Forms A11y API",
                Enabled = true
            });
            db.ApiScopes.Add(new ApiScope
            {
                Name = "forms.a11y.scope",
                DisplayName = "Forms A11y Scope",
                Enabled = true
            });
            db.IdentityResources.Add(new IdentityResource
            {
                Name = "forms.a11y.resource",
                DisplayName = "Forms A11y Resource",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Should_RequireUsernameAndPassword_When_Login()
    {
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync("/Account/Login");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument loginDoc = await GetDocumentAsync(response);
        Assert.NotNull(loginDoc.QuerySelector("form[novalidate]"));
        Assert.NotNull(loginDoc.QuerySelector(".required-fields-legend"));
        Assert.Equal("true", loginDoc.QuerySelector("input[name='Input.Username']")?.GetAttribute("aria-required"));
        Assert.Equal("true", loginDoc.QuerySelector("input[name='Input.Password']")?.GetAttribute("aria-required"));
        AssertAllRequiredAsterisksHidden(loginDoc);
    }

    [Fact]
    public async Task Should_LinkHelpAndValidationMessages_When_TokenSettings()
    {
        await EnsureFormDataAsync();
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync("/Admin/Clients/TokenSettings/forms-a11y-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument tokenDoc = await GetDocumentAsync(response);
        Assert.Equal("access-token-lifetime-help access-token-lifetime-error",
            tokenDoc.QuerySelector("input[name='Input.AccessTokenLifetime']")?.GetAttribute("aria-describedby"));
        Assert.Equal("identity-token-lifetime-help identity-token-lifetime-error",
            tokenDoc.QuerySelector("input[name='Input.IdentityTokenLifetime']")?.GetAttribute("aria-describedby"));
        Assert.Equal("refresh-token-usage-reuse-help refresh-token-usage-onetime-help",
            tokenDoc.QuerySelector("select[name='Input.RefreshTokenUsage']")?.GetAttribute("aria-describedby"));
        Assert.Equal("refresh-token-expiration-absolute-help refresh-token-expiration-sliding-help",
            tokenDoc.QuerySelector("select[name='Input.RefreshTokenExpiration']")?.GetAttribute("aria-describedby"));
        Assert.Null(tokenDoc.QuerySelector("input[type='checkbox'][aria-required='true']"));
        Assert.NotNull(tokenDoc.QuerySelector("h2.subsection-heading"));
        Assert.Empty(tokenDoc.QuerySelectorAll("h3.subsection-heading"));
    }

    [Fact]
    public async Task Should_LabelGrantTypeFieldset_When_Authentication()
    {
        await EnsureFormDataAsync();
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync("/Admin/Clients/Authentication/forms-a11y-client");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument authDoc = await GetDocumentAsync(response);
        Assert.NotNull(authDoc.QuerySelector(".required-fields-legend"));
        Assert.NotNull(authDoc.QuerySelector("fieldset[aria-describedby='grant-types-requirement'] > legend .required[aria-hidden='true']"));
        Assert.NotNull(authDoc.QuerySelector("h2.subsection-heading"));
        Assert.Empty(authDoc.QuerySelectorAll("h3.subsection-heading"));
        AssertAllRequiredAsterisksHidden(authDoc);
    }

    [Fact]
    public async Task Should_UseConsistentHeadingsAndRequiredMarkers_When_ApiEditor()
    {
        await EnsureFormDataAsync();
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync("/Admin/Apis/Editor?name=forms.a11y.api&tab=scopes");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument apiEditorDoc = await GetDocumentAsync(response);
        Assert.Empty(apiEditorDoc.QuerySelectorAll("h3.section-title"));
        Assert.True(apiEditorDoc.QuerySelectorAll("h2.section-title").Length >= 4);
        Assert.NotEmpty(apiEditorDoc.QuerySelectorAll(".required-fields-legend"));
        Assert.Equal("true", apiEditorDoc.QuerySelector("input#basics-name")?.GetAttribute("aria-required"));
        Assert.Equal("true", apiEditorDoc.QuerySelector("input#new-scope-name")?.GetAttribute("aria-required"));
        Assert.Equal("true", apiEditorDoc.QuerySelector("input#new-claim-type")?.GetAttribute("aria-required"));
        AssertAllRequiredAsterisksHidden(apiEditorDoc);
    }

    [Theory]
    [InlineData("/Admin/Clients/Basics/forms-a11y-client")]
    [InlineData("/Admin/Clients/Clone/forms-a11y-client")]
    [InlineData("/Admin/ApiScopes/Create")]
    [InlineData("/Admin/ApiScopes/Edit?name=forms.a11y.scope")]
    [InlineData("/Admin/IdentityResources/Create")]
    [InlineData("/Admin/IdentityResources/Edit?name=forms.a11y.resource")]
    public async Task Should_ProvideAccessibleHelpAndRequiredMarkers_When_RenderingForm(string url)
    {
        await EnsureFormDataAsync();
        using var client = fixture.CreateClient();
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument doc = await GetDocumentAsync(response);
        Assert.NotEmpty(doc.QuerySelectorAll(".required-fields-legend"));
        AssertAllRequiredAsterisksHidden(doc);

        foreach (IElement help in doc.QuerySelectorAll("small.form-text"))
        {
            Assert.False(string.IsNullOrWhiteSpace(help.Id), $"{url}: <small class='form-text'> is missing an id.");
            bool referenced = doc.QuerySelectorAll("[aria-describedby]")
                .Any(el => el.GetAttribute("aria-describedby")!
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Contains(help.Id, StringComparer.Ordinal));
            Assert.True(referenced, $"{url}: help text #{help.Id} is not referenced by any aria-describedby.");
        }
    }

    private static void AssertAllRequiredAsterisksHidden(IDocument document)
    {
        IHtmlCollection<IElement> requiredMarkers = document.QuerySelectorAll("span.required");
        Assert.NotEmpty(requiredMarkers);
        foreach (IElement marker in requiredMarkers)
        {
            Assert.Equal("true", marker.GetAttribute("aria-hidden"));
        }
    }

    [Fact]
    public async Task Should_RenderGroupErrorAndMarkUriInputsInvalid_When_CreatingOrAuthenticatingClientsWithInvalidUris()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = "uri-a11y-client",
                ClientName = "URI A11y Client",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // Clients/Create invalid URIs
        (string createToken, string? createCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Create");
        using HttpResponseMessage createPost = await PostFormAsync(client, "/Admin/Clients/Create", createToken, createCookie, new Dictionary<string, string>
        {
            ["Input.ClientId"] = "valid-client-id",
            ["Input.ClientName"] = "Valid Client Name",
            ["Input.GrantTypes"] = "authorization_code",
            ["Input.RedirectUris"] = "not-a-valid-uri",
            ["Input.PostLogoutRedirectUris"] = "also-invalid",
            ["Input.CorsOrigins"] = "https://example.com/with-path"
        });
        Assert.Equal(HttpStatusCode.OK, createPost.StatusCode);
        IDocument createDoc = await GetDocumentAsync(createPost);

        AssertInvalidControlHasValidErrorLink(createDoc, "input[name='Input.RedirectUris']");
        AssertInvalidControlHasValidErrorLink(createDoc, "input[name='Input.PostLogoutRedirectUris']");
        AssertInvalidControlHasValidErrorLink(createDoc, "input[name='Input.CorsOrigins']");
        Assert.False(string.IsNullOrWhiteSpace(createDoc.GetElementById("redirect-uris-container-error")?.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(createDoc.GetElementById("postlogout-uris-container-error")?.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(createDoc.GetElementById("cors-origins-container-error")?.TextContent));

        // Clients/Authentication invalid URIs
        (string authToken, string? authCookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Authentication/uri-a11y-client");
        using HttpResponseMessage authPost = await PostFormAsync(client, "/Admin/Clients/Authentication/uri-a11y-client", authToken, authCookie, new Dictionary<string, string>
        {
            ["Input.GrantTypes"] = "authorization_code",
            ["Input.RedirectUris"] = "ftp://invalid.example",
            ["Input.PostLogoutRedirectUris"] = "invalid-postlogout",
            ["Input.CorsOrigins"] = "not-an-origin"
        });
        Assert.Equal(HttpStatusCode.OK, authPost.StatusCode);
        IDocument authDoc = await GetDocumentAsync(authPost);

        AssertInvalidControlHasValidErrorLink(authDoc, "input[name='Input.RedirectUris']");
        AssertInvalidControlHasValidErrorLink(authDoc, "input[name='Input.PostLogoutRedirectUris']");
        AssertInvalidControlHasValidErrorLink(authDoc, "input[name='Input.CorsOrigins']");
        Assert.False(string.IsNullOrWhiteSpace(authDoc.GetElementById("redirect-uris-container-error")?.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(authDoc.GetElementById("post-logout-uris-container-error")?.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(authDoc.GetElementById("cors-origins-container-error")?.TextContent));
    }

    [Fact]
    public async Task Should_RedisplayWithPreservedValueAriaInvalidAndInlineError_When_ClientsDetailsInvalidDeleteConfirmation()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client
            {
                ClientId = "delete-a11y-client",
                ClientName = "Delete A11y Client",
                Enabled = false
            });
            await db.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Admin/Clients/Details/delete-a11y-client");

        using HttpResponseMessage post = await PostFormAsync(client, "/Admin/Clients/Details/delete-a11y-client?handler=Delete", token, cookie, new Dictionary<string, string>
        {
            ["DeleteConfirmation"] = "WRONG"
        });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        AssertInvalidControlHasValidErrorLink(doc, "#delete-confirmation");
        var input = doc.QuerySelector("#delete-confirmation") as IHtmlInputElement;
        Assert.NotNull(input);
        Assert.Equal("WRONG", input!.Value);
        Assert.Equal("delete-confirmation-error", input.GetAttribute("aria-describedby"));
        Assert.Contains("Type DELETE exactly", doc.GetElementById("delete-confirmation-error")?.TextContent ?? string.Empty);
    }

    [Fact]
    public async Task Should_RenderInlineErrorsWithMatchingDescribedBy_When_ApisEditorInvalidBasicsDisplayNameAndDescription()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.ApiResources.Add(new ApiResource
            {
                Name = "basics-a11y-api",
                DisplayName = "Basics API",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Admin/Apis/Editor?name=basics-a11y-api");

        using HttpResponseMessage post = await PostFormAsync(client, "/Admin/Apis/Editor?handler=SaveBasics", token, cookie, new Dictionary<string, string>
        {
            ["Name"] = "basics-a11y-api",
            ["Basics.Name"] = "basics-a11y-api",
            ["Basics.DisplayName"] = new string('d', 300),
            ["Basics.Description"] = new string('e', 1500)
        });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        AssertInvalidControlHasValidErrorLink(doc, "#basics-display-name");
        AssertInvalidControlHasValidErrorLink(doc, "#basics-description");
        Assert.False(string.IsNullOrWhiteSpace(doc.GetElementById("basics-display-name-error")?.TextContent));
        Assert.False(string.IsNullOrWhiteSpace(doc.GetElementById("basics-description-error")?.TextContent));
    }

    [Fact]
    public async Task Should_RenderInlineErrorAndPreserveHelpText_When_EditingScopesOrIdentityResourcesWithInvalidClaimType()
    {
        AdminWebFactory factory = CreateFactory();
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ConfigurationDbContext db = scope.ServiceProvider.GetRequiredService<ConfigurationDbContext>();
            db.ApiScopes.Add(new ApiScope
            {
                Name = "claim-a11y.scope",
                DisplayName = "Claim Scope",
                Enabled = true
            });
            db.IdentityResources.Add(new IdentityResource
            {
                Name = "claim-a11y.resource",
                DisplayName = "Claim Resource",
                Enabled = true
            });
            await db.SaveChangesAsync();
        }

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // ApiScopes/Edit invalid claim type
        (string scopeToken, string? scopeCookie) = await GetAntiForgeryAsync(client, "/Admin/ApiScopes/Edit?name=claim-a11y.scope");
        using HttpResponseMessage scopePost = await PostFormAsync(client, "/Admin/ApiScopes/Edit?handler=AddClaim&name=claim-a11y.scope", scopeToken, scopeCookie, new Dictionary<string, string>
        {
            ["Claim.ClaimType"] = "   "
        });
        Assert.Equal(HttpStatusCode.OK, scopePost.StatusCode);
        IDocument scopeDoc = await GetDocumentAsync(scopePost);
        AssertInvalidControlHasValidErrorLink(scopeDoc, "#new-claim-type");
        Assert.False(string.IsNullOrWhiteSpace(scopeDoc.GetElementById("new-claim-type-error")?.TextContent));

        // IdentityResources/Edit invalid claim type
        (string resToken, string? resCookie) = await GetAntiForgeryAsync(client, "/Admin/IdentityResources/Edit?name=claim-a11y.resource");
        using HttpResponseMessage resPost = await PostFormAsync(client, "/Admin/IdentityResources/Edit?handler=AddClaim&name=claim-a11y.resource", resToken, resCookie, new Dictionary<string, string>
        {
            ["Claim.ClaimType"] = "   "
        });
        Assert.Equal(HttpStatusCode.OK, resPost.StatusCode);
        IDocument resDoc = await GetDocumentAsync(resPost);
        AssertInvalidControlHasValidErrorLink(resDoc, "#new-claim-type");
        string? resDescribedBy = resDoc.QuerySelector("#new-claim-type")?.GetAttribute("aria-describedby");
        Assert.Contains("new-claim-type-help", resDescribedBy ?? string.Empty);
        Assert.Contains("new-claim-type-error", resDescribedBy ?? string.Empty);
        Assert.NotNull(resDoc.GetElementById("new-claim-type-help"));
        Assert.False(string.IsNullOrWhiteSpace(resDoc.GetElementById("new-claim-type-error")?.TextContent));
    }

    [Fact]
    public async Task Should_ActivateGenerateTabAndAnnounceError_When_ClientsSecretsGeneratePostFails()
    {
        AdminWebFactory factory = CreateFactory();
        string clientId = $"secrets-a11y-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client { ClientId = clientId, ClientName = "Secrets A11y Client", Enabled = true });
            await db.SaveChangesAsync();
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, $"/Admin/Clients/Secrets/{clientId}");

        using HttpResponseMessage post = await PostFormAsync(
            client,
            $"/Admin/Clients/Secrets/{clientId}?handler=Generate",
            token,
            cookie,
            new Dictionary<string, string>
            {
                ["Description"] = new string('s', 2500)
            });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        IHtmlCollection<IElement> tabs = doc.QuerySelectorAll("#client-secrets-tabs > ck-tab");
        Assert.Equal(2, tabs.Length);
        Assert.Null(tabs[0].GetAttribute("active"));
        Assert.Equal("active", tabs[1].GetAttribute("active"));

        IElement? summary = tabs[1].QuerySelector(".validation-summary.validation-summary-errors[role='alert']");
        Assert.NotNull(summary);
        Assert.False(string.IsNullOrWhiteSpace(summary!.TextContent));
        AssertInvalidControlHasValidErrorLink(doc, "input[name='Description']");
    }

    [Fact]
    public async Task Should_ActivateConsentTabAndShowInlineError_When_TokenSettingsRefreshLifetimeInvalid()
    {
        AdminWebFactory factory = CreateFactory();
        string clientId = $"token-tab-a11y-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.Clients.Add(new Client { ClientId = clientId, ClientName = "Token Tab Client", Enabled = true });
            await db.SaveChangesAsync();
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, $"/Admin/Clients/TokenSettings/{clientId}");

        using HttpResponseMessage post = await PostFormAsync(
            client,
            $"/Admin/Clients/TokenSettings/{clientId}",
            token,
            cookie,
            new Dictionary<string, string>
            {
                ["Input.AccessTokenLifetime"] = "3600",
                ["Input.IdentityTokenLifetime"] = "300",
                ["Input.AllowOfflineAccess"] = "true",
                ["Input.RefreshTokenUsage"] = "1",
                ["Input.RefreshTokenExpiration"] = "1",
                ["Input.AbsoluteRefreshTokenLifetime"] = "10",
                ["Input.SlidingRefreshTokenLifetime"] = "1296000"
            });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        IHtmlCollection<IElement> tabs = doc.QuerySelectorAll("#client-token-settings-tabs > ck-tab");
        Assert.Equal(2, tabs.Length);
        Assert.Null(tabs[0].GetAttribute("active"));
        Assert.Equal("active", tabs[1].GetAttribute("active"));
        AssertInvalidControlHasValidErrorLink(doc, "input[name='Input.AbsoluteRefreshTokenLifetime']");
    }

    [Fact]
    public async Task Should_MarkInputNameInvalidWithInlineError_When_CreatingDuplicateApiScopeOrIdentityResource()
    {
        AdminWebFactory factory = CreateFactory();
        string scopeName = $"dup.scope.{Guid.NewGuid():N}";
        string resourceName = $"dup.resource.{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.ApiScopes.Add(new ApiScope { Name = scopeName, DisplayName = "Existing Scope", Enabled = true });
            db.IdentityResources.Add(new IdentityResource { Name = resourceName, DisplayName = "Existing Resource", Enabled = true });
            await db.SaveChangesAsync();
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        (string scopeToken, string? scopeCookie) = await GetAntiForgeryAsync(client, "/Admin/ApiScopes/Create");
        using HttpResponseMessage scopePost = await PostFormAsync(client, "/Admin/ApiScopes/Create", scopeToken, scopeCookie, new Dictionary<string, string>
        {
            ["Input.Name"] = scopeName
        });
        Assert.Equal(HttpStatusCode.OK, scopePost.StatusCode);
        IDocument scopeDoc = await GetDocumentAsync(scopePost);
        AssertInvalidControlHasValidErrorLink(scopeDoc, "input[name='Input.Name']");
        Assert.False(string.IsNullOrWhiteSpace(scopeDoc.GetElementById("scope-name-error")?.TextContent));

        (string resToken, string? resCookie) = await GetAntiForgeryAsync(client, "/Admin/IdentityResources/Create");
        using HttpResponseMessage resPost = await PostFormAsync(client, "/Admin/IdentityResources/Create", resToken, resCookie, new Dictionary<string, string>
        {
            ["Input.Name"] = resourceName
        });
        Assert.Equal(HttpStatusCode.OK, resPost.StatusCode);
        IDocument resDoc = await GetDocumentAsync(resPost);
        AssertInvalidControlHasValidErrorLink(resDoc, "input[name='Input.Name']");
        Assert.False(string.IsNullOrWhiteSpace(resDoc.GetElementById("resource-name-error")?.TextContent));
    }

    [Fact]
    public async Task Should_ShowInlineScopeDisplayNameErrorAndTabValidationSummaries_When_ApisEditorCreateScopeFails()
    {
        AdminWebFactory factory = CreateFactory();
        string apiName = $"scopes-a11y-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async sp =>
        {
            ConfigurationDbContext db = sp.GetRequiredService<ConfigurationDbContext>();
            db.ApiResources.Add(new ApiResource { Name = apiName, DisplayName = "Scopes A11y API", Enabled = true });
            await db.SaveChangesAsync();
        });

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, $"/Admin/Apis/Editor?name={apiName}&tab=scopes");

        using HttpResponseMessage post = await PostFormAsync(
            client,
            $"/Admin/Apis/Editor?handler=CreateScope&name={apiName}",
            token,
            cookie,
            new Dictionary<string, string>
            {
                ["CreateScope.ScopeName"] = $"{apiName}.read",
                ["CreateScope.ScopeDisplayName"] = new string('d', 300)
            });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        IElement? scopesTab = doc.QuerySelector("#api-resource-editor-tabs > ck-tab[data-tab='scopes']");
        Assert.NotNull(scopesTab);
        Assert.Equal("active", scopesTab!.GetAttribute("active"));
        AssertInvalidControlHasValidErrorLink(doc, "input[name='CreateScope.ScopeDisplayName']");
        Assert.False(string.IsNullOrWhiteSpace(doc.GetElementById("new-scope-display-name-error")?.TextContent));
    }

    [Fact]
    public async Task Should_RenderRoleAlertValidationSummariesOnSecretsScopesAndClaimsForms_When_ApisEditorHasModelLevelError()
    {
        var mockApiService = new Mock<IdentityServerProject.Services.Apis.IApiResourceEditorService>();
        var editorModel = new IdentityServerProject.Services.Apis.ApiResourceEditorModel
        {
            IsNew = false,
            Name = "summary.api",
            DisplayName = "Summary API",
            Description = "Summary description",
            Enabled = true,
            Secrets = [],
            Scopes = [],
            Claims = []
        };
        mockApiService.Setup(s => s.GetForEditAsync(
                IdentityServerProject.Services.Scopes.ScopeName.Create("summary.api"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(editorModel);
        mockApiService.Setup(s => s.GetAllApiScopeNamesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(["summary.existing"]);
        mockApiService.Setup(s => s.AddSecretAsync(
                It.IsAny<IdentityServerProject.Services.Apis.AddApiResourceSecretCommand>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(IdentityServerProject.Services.Apis.ApiResourceAddSecretResult.ValidationFailure(
                string.Empty, "Secret generation blocked by policy."));

        WebApplicationFactory<Program> factory = CreateFactory().WithWebHostBuilder(b =>
            b.ConfigureTestServices(s => s.AddSingleton(mockApiService.Object)));
        _disposables.Add(factory);

        using HttpClient client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        (string token, string? cookie) = await GetAntiForgeryAsync(client, "/Admin/Apis/Editor?name=summary.api&tab=secrets");

        using HttpResponseMessage post = await PostFormAsync(
            client,
            "/Admin/Apis/Editor?handler=AddSecret&name=summary.api",
            token,
            cookie,
            new Dictionary<string, string>
            {
                ["Secret.Description"] = "Test"
            });

        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        IDocument doc = await GetDocumentAsync(post);

        IElement? secretsTab = doc.QuerySelector("#api-resource-editor-tabs > ck-tab[data-tab='secrets']");
        Assert.NotNull(secretsTab);
        Assert.Equal("active", secretsTab!.GetAttribute("active"));

        IElement? secretsSummary = doc.QuerySelector("ck-tab[data-tab='secrets'] form .validation-summary.validation-summary-errors[role='alert']");
        IElement? scopesSummary = doc.QuerySelector("ck-tab[data-tab='scopes'] form .validation-summary.validation-summary-errors[role='alert']");
        IElement? claimsSummary = doc.QuerySelector("ck-tab[data-tab='claims'] form .validation-summary.validation-summary-errors[role='alert']");

        Assert.NotNull(secretsSummary);
        Assert.NotNull(scopesSummary);
        Assert.NotNull(claimsSummary);
        Assert.Contains("Secret generation blocked by policy.", secretsSummary!.TextContent);
    }
}
