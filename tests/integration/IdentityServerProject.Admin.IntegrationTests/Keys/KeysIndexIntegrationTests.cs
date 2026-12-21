using static IdentityServerProject.Admin.IntegrationTests.Infrastructure.HtmlTestHelpers;
using System.Net;
using System.Security.Cryptography;
using AngleSharp.Dom;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace IdentityServerProject.Admin.IntegrationTests.Keys;

public class KeysIndexIntegrationTests(AdminPageFactory<IKeyMaterialService> fixture) : IClassFixture<AdminPageFactory<IKeyMaterialService>>
{
    private HttpClient CreateClient(IKeyMaterialService keyMaterialService) =>
        fixture.CreatePageClient(keyMaterialService);

    [Fact]
    public async Task Should_RenderKeysTable_When_GetWithKeysIndex()
    {
        using var rsa = RSA.Create(2048);
        var rsaKey = new RsaSecurityKey(rsa.ExportParameters(true)) { KeyId = "test-rsa-key-1" };

        var mock = new Mock<IKeyMaterialService>();
        mock.Setup(s => s.GetValidationKeysAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SecurityKeyInfo>
            {
                new()
                {
                    Key = rsaKey,
                    SigningAlgorithm = "RS256"
                }
            });

        using HttpClient client = CreateClient(mock.Object);
        using HttpResponseMessage response = await client.GetAsync("/Admin/Keys");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        IElement? table = document.QuerySelector("ck-responsive-table");
        Assert.NotNull(table);
        Assert.Contains("test-rsa-key-1", document.Body?.TextContent);
        Assert.Contains("RS256", document.Body?.TextContent);
    }

    [Fact]
    public async Task Should_RenderEmptyState_When_GetWithKeysIndexEmptyKeys()
    {
        var mock = new Mock<IKeyMaterialService>();
        mock.Setup(s => s.GetValidationKeysAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<SecurityKeyInfo>());

        using HttpClient client = CreateClient(mock.Object);
        using HttpResponseMessage response = await client.GetAsync("/Admin/Keys");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        IElement? emptyState = document.QuerySelector(".empty-state");
        Assert.NotNull(emptyState);
        Assert.Contains("No keys found", emptyState!.TextContent);
    }
}