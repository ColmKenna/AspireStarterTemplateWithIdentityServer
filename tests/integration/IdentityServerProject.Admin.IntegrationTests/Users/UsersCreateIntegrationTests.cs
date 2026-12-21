using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

public class UsersCreateIntegrationTests(AdminPageFactory<IUserCreateService> fixture) : IClassFixture<AdminPageFactory<IUserCreateService>>
{
    private HttpClient CreateClient(IUserCreateService userCreateService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(userCreateService, allowAutoRedirect);

    private static IUserCreateService MockService(UserCreateResult? result = null)
    {
        var mock = new Mock<IUserCreateService>();
        mock.Setup(s => s.CreateUserAsync(It.IsAny<UserCreateInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result ?? UserCreateResult.Succeeded("new-user-id"));
        return mock.Object;
    }

    private static Dictionary<string, string> ValidFormValues(string token) => new()
    {
        { "__RequestVerificationToken", token },
        { "Input.UserName", "jane.doe" },
        { "Input.Email", "jane.doe@example.com" },
        { "Input.FullName", "Jane Doe" },
        { "Input.Password", "Password123!" },
        { "Input.ConfirmPassword", "Password123!" }
    };

    [Fact]
    public async Task Should_ReturnForm_When_Get()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Users/Create");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.NotNull(document.QuerySelector("input[name='Input.UserName']"));
        Assert.NotNull(document.QuerySelector("input[name='Input.Email']"));
        Assert.NotNull(document.QuerySelector("input[name='Input.Password']"));
        Assert.NotNull(document.QuerySelector("input[name='Input.ConfirmPassword']"));
    }

    [Fact]
    public async Task Should_RenderPolicyDrivenPasswordAndConfirmHintsLinkedBeforeErrors_When_Get()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Users/Create");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        IElement? passwordInput = document.QuerySelector("input[name='Input.Password']");
        IElement? passwordHint = document.QuerySelector("small#password-policy-help.form-text");
        Assert.NotNull(passwordInput);
        Assert.NotNull(passwordHint);
        Assert.Equal("password-policy-help password-error", passwordInput!.GetAttribute("aria-describedby"));
        Assert.Equal(
            "At least 8 characters, including an uppercase letter, a lowercase letter, a number, and a symbol.",
            passwordHint!.TextContent.Trim());

        IElement? confirmInput = document.QuerySelector("input[name='Input.ConfirmPassword']");
        IElement? confirmHint = document.QuerySelector("small#confirm-password-help.form-text");
        Assert.NotNull(confirmInput);
        Assert.NotNull(confirmHint);
        Assert.Equal("confirm-password-help confirm-password-error", confirmInput!.GetAttribute("aria-describedby"));
        Assert.Contains("confirm", confirmHint!.TextContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_UpdateRenderedPasswordPolicyHint_When_IdentityOptionsChange()
    {
        using var customFactory = fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(MockService());
                services.PostConfigure<IdentityOptions>(options =>
                {
                    options.Password.RequiredLength = 12;
                    options.Password.RequireUppercase = true;
                    options.Password.RequireLowercase = true;
                    options.Password.RequireDigit = true;
                    options.Password.RequireNonAlphanumeric = false;
                    options.Password.RequiredUniqueChars = 4;
                });
            });
        });

        using HttpClient httpClient = customFactory.CreateClient();
        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Users/Create");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? passwordHint = document.QuerySelector("small#password-policy-help.form-text");
        Assert.NotNull(passwordHint);
        Assert.Equal(
            "At least 12 characters, including an uppercase letter, a lowercase letter, and a number, with at least 4 unique characters.",
            passwordHint!.TextContent.Trim());
    }

    [Fact]
    public async Task Should_RedirectToIndex_When_PostWithValidSubmission()
    {
        var mock = new Mock<IUserCreateService>();
        mock.Setup(s => s.CreateUserAsync(It.IsAny<UserCreateInputModel>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserCreateResult.Succeeded("new-user-id"));

        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Create");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Create")
        {
            Content = new FormUrlEncodedContent(ValidFormValues(token))
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Admin/Users", response.Headers.Location?.OriginalString);

        mock.Verify(s => s.CreateUserAsync(
            It.Is<UserCreateInputModel>(i => i.UserName == "jane.doe" && i.Email == "jane.doe@example.com"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Should_RedisplayFormWithError_When_PostWithDuplicateUserName()
    {
        using HttpClient httpClient = CreateClient(
            MockService(UserCreateResult.Failed(new List<string> { "Username 'jane.doe' is already taken." })),
            false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Create");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Create")
        {
            Content = new FormUrlEncodedContent(ValidFormValues(token))
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? summary = document.QuerySelector(".validation-summary");
        Assert.NotNull(summary);
        Assert.Contains("already taken", summary!.TextContent);
    }

    [Fact]
    public async Task Should_RedisplayFormWithError_When_PostWithDuplicateEmail()
    {
        using HttpClient httpClient = CreateClient(
            MockService(UserCreateResult.Failed(new List<string> { "Email 'jane.doe@example.com' is already taken." })),
            false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Create");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Create")
        {
            Content = new FormUrlEncodedContent(ValidFormValues(token))
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? summary = document.QuerySelector(".validation-summary");
        Assert.NotNull(summary);
        Assert.Contains("Email", summary!.TextContent);
    }

    [Fact]
    public async Task Should_RedisplayFormWithValidationErrorWithoutCallingService_When_PostWithPasswordMismatch()
    {
        var mock = new Mock<IUserCreateService>();
        using HttpClient httpClient = CreateClient(mock.Object, false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Create");

        Dictionary<string, string> formValues = ValidFormValues(token);
        formValues["Input.ConfirmPassword"] = "SomethingElse123!";

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Create")
        {
            Content = new FormUrlEncodedContent(formValues)
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.NotNull(document.QuerySelector(".validation-summary.validation-summary-errors"));
        Assert.Equal("Password and confirmation password do not match", document.QuerySelector("#confirm-password-error")!.TextContent);

        mock.Verify(s => s.CreateUserAsync(It.IsAny<UserCreateInputModel>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Should_RedisplayFormWithError_When_PostWithWeakPasswordRejectedByService()
    {
        using HttpClient httpClient = CreateClient(
            MockService(UserCreateResult.Failed(new List<string>
                { "Passwords must have at least one non alphanumeric character." })),
            false);
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Create");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Create")
        {
            Content = new FormUrlEncodedContent(ValidFormValues(token))
        };
        request.Headers.Add("Cookie", cookie);

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        Assert.Contains("Passwords must have at least one non alphanumeric character.",
            document.QuerySelector(".validation-summary.validation-summary-errors")!.TextContent);
    }
}