using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using AngleSharp.Dom;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Services.Users;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Users;

public class UsersResetPasswordIntegrationTests(AdminPageFactory<IUserDetailsService> fixture)
    : IClassFixture<AdminPageFactory<IUserDetailsService>>
{
    private HttpClient CreateClient(IUserDetailsService userDetailsService, bool allowAutoRedirect = true) =>
        fixture.CreatePageClient(userDetailsService, allowAutoRedirect);

    private static IUserDetailsService MockService()
    {
        var mock = new Mock<IUserDetailsService>();
        mock.Setup(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserActionContext context, CancellationToken _) => new UserDetailsModel
            {
                Id = context.Target.Value,
                UserName = "jane.doe",
                Email = "jane.doe@example.com",
                FullName = "Jane Doe"
            });
        return mock.Object;
    }

    [Fact]
    public async Task Should_RenderPolicyDrivenPasswordAndConfirmHintsLinkedBeforeErrors_When_Get()
    {
        using HttpClient httpClient = CreateClient(MockService());

        using HttpResponseMessage response = await httpClient.GetAsync("/Admin/Users/ResetPassword/test-user");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);

        IElement? newPasswordInput = document.QuerySelector("input[name='Input.NewPassword']");
        IElement? newPasswordHint = document.QuerySelector("small#new-password-policy-help.form-text");
        Assert.NotNull(newPasswordInput);
        Assert.NotNull(newPasswordHint);
        Assert.Equal("new-password-policy-help new-password-error", newPasswordInput!.GetAttribute("aria-describedby"));
        Assert.Equal(
            "At least 8 characters, including an uppercase letter, a lowercase letter, a number, and a symbol.",
            newPasswordHint!.TextContent.Trim());

        IElement? confirmInput = document.QuerySelector("input[name='Input.ConfirmPassword']");
        IElement? confirmHint = document.QuerySelector("small#confirm-password-help.form-text");
        Assert.NotNull(confirmInput);
        Assert.NotNull(confirmHint);
        Assert.Equal("confirm-password-help confirm-password-error", confirmInput!.GetAttribute("aria-describedby"));
        Assert.Contains("confirm", confirmHint!.TextContent, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Should_PreserveHelpIdBeforeErrorId_When_PostWithPasswordMismatch()
    {
        using HttpClient httpClient = CreateClient(MockService(), false);
        const string url = "/Admin/Users/ResetPassword/test-user";
        (string token, string cookie) = await ExtractAntiForgeryTokenAndCookieAsync(httpClient, url);

        using var request = CreatePostWithAntiforgery(url, cookie, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Input.NewPassword"] = "Password123!",
            ["Input.ConfirmPassword"] = "Different123!"
        }));

        using HttpResponseMessage response = await httpClient.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        IDocument document = await GetDocumentAsync(response);
        IElement? confirmInput = document.QuerySelector("input[name='Input.ConfirmPassword']");
        Assert.NotNull(confirmInput);
        Assert.Equal("true", confirmInput!.GetAttribute("aria-invalid"));
        Assert.Equal("confirm-password-help confirm-password-error", confirmInput.GetAttribute("aria-describedby"));
    }
}
