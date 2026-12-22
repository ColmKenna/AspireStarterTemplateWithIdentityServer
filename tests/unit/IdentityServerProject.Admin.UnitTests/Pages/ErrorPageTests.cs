using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Pages;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Hosting;
using Moq;

namespace IdentityServerProject.Admin.UnitTests.Pages;

public sealed class ErrorPageTests
{
    [Theory]
    [InlineData("Development", "Invalid scope")]
    [InlineData("Production", null)]
    public async Task Should_ShowReasonOnlyInDevelopment_When_SignInRequestWasRefused(
        string environmentName, string? expectedReason)
    {
        var interaction = new Mock<IIdentityServerInteractionService>();
        interaction.Setup(i => i.GetErrorContextAsync("error-id", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ErrorMessage { Error = "invalid_scope", ErrorDescription = "Invalid scope" });
        var environment = new Mock<IHostEnvironment>();
        environment.Setup(e => e.EnvironmentName).Returns(environmentName);
        var page = new ErrorModel(interaction.Object, environment.Object)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        await page.OnGetAsync("error-id");

        Assert.Equal("invalid_scope", page.SignInErrorCode);
        Assert.Equal(expectedReason, page.SignInErrorReason);
    }
}
