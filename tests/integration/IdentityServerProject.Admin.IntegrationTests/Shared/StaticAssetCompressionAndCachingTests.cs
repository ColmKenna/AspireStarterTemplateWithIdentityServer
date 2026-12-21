using System.IO.Compression;
using System.Net;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace IdentityServerProject.Admin.IntegrationTests.Shared;

/// <summary>
///     Verifies Brotli/Gzip compression, version-aware cache headers, anonymous public asset access,
///     and BREACH protection (uncompressed dynamic HTML) for IdentityServerProject static assets.
/// </summary>
public sealed class StaticAssetCompressionAndCachingTests(AdminWebFactory fixture)
    : IClassFixture<AdminWebFactory>
{
    private static readonly string[] AllIdentityServerStaticAssets =
    [
        "/css/admin.css",
        "/css/public.css",
        "/css/shared.css",
        "/js/admin.js",
        "/js/api-resource-editor.js",
        "/js/client-presets.js",
        "/js/client-secrets.js",
        "/js/client-token-settings.js",
        "/js/client-uri-rows.js",
        "/js/grant-list.js",
        "/js/identity-resource-create.js",
        "/js/identity-resource-list.js",
        "/js/tab-query-sync.js",
        "/js/user-details.js",
        "/lib/ck-responsive-table-webcomponent/index.esm.js",
        "/lib/ck-tabs-webcomponent/index.esm.js"
    ];

    private HttpClient CreateHttpsClient(string? identity = null)
    {
        HttpClient client = fixture.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost:7201"),
            AllowAutoRedirect = false
        });

        if (identity is not null)
            client.DefaultRequestHeaders.Add("X-Test-Auth", identity);

        return client;
    }

    [Theory]
    [InlineData("/css/admin.css", "text/css")]
    [InlineData("/js/admin.js", "text/javascript")]
    [InlineData("/lib/ck-responsive-table-webcomponent/index.esm.js", "text/javascript")]
    public async Task Should_ReturnBrotliCompressedAssetWithVaryHeader_When_AcceptEncodingIncludesBrotli(
        string assetPath,
        string expectedMediaType)
    {
        using HttpClient client = CreateHttpsClient();

        using HttpResponseMessage rawResponse = await client.GetAsync(assetPath);
        Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
        byte[] rawBytes = await rawResponse.Content.ReadAsByteArrayAsync();

        using HttpRequestMessage request = new(HttpMethod.Get, assetPath);
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedMediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["br"], [.. response.Content.Headers.ContentEncoding]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        byte[] compressedBytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(
            compressedBytes.Length < rawBytes.Length,
            $"Expected Brotli size ({compressedBytes.Length} B) to be smaller than raw ({rawBytes.Length} B) for {assetPath}.");
        Assert.Equal(rawBytes, DecompressBrotli(compressedBytes));
    }

    [Theory]
    [InlineData("/css/admin.css", "text/css")]
    [InlineData("/js/admin.js", "text/javascript")]
    public async Task Should_ReturnGzipCompressedAssetWithVaryHeader_When_AcceptEncodingIsGzip(
        string assetPath,
        string expectedMediaType)
    {
        using HttpClient client = CreateHttpsClient();

        using HttpResponseMessage rawResponse = await client.GetAsync(assetPath);
        Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
        byte[] rawBytes = await rawResponse.Content.ReadAsByteArrayAsync();

        using HttpRequestMessage request = new(HttpMethod.Get, assetPath);
        request.Headers.AcceptEncoding.ParseAdd("gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expectedMediaType, response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(["gzip"], [.. response.Content.Headers.ContentEncoding]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        byte[] compressedBytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(
            compressedBytes.Length < rawBytes.Length,
            $"Expected Gzip size ({compressedBytes.Length} B) to be smaller than raw ({rawBytes.Length} B) for {assetPath}.");
        Assert.Equal(rawBytes, DecompressGzip(compressedBytes));
    }

    [Fact]
    public async Task Should_AchieveExpectedTransferSizeReduction_When_CompressingAdminAndAllStaticAssets()
    {
        using HttpClient client = CreateHttpsClient();

        long totalRawBytes = 0;
        long totalGzipBytes = 0;
        long totalBrotliBytes = 0;

        foreach (string assetPath in AllIdentityServerStaticAssets)
        {
            using HttpResponseMessage rawResponse = await client.GetAsync(assetPath);
            Assert.Equal(HttpStatusCode.OK, rawResponse.StatusCode);
            byte[] rawBytes = await rawResponse.Content.ReadAsByteArrayAsync();
            totalRawBytes += rawBytes.Length;

            using HttpRequestMessage gzipRequest = new(HttpMethod.Get, assetPath);
            gzipRequest.Headers.AcceptEncoding.ParseAdd("gzip");
            using HttpResponseMessage gzipResponse = await client.SendAsync(gzipRequest);
            Assert.Equal(HttpStatusCode.OK, gzipResponse.StatusCode);
            Assert.Equal(["gzip"], [.. gzipResponse.Content.Headers.ContentEncoding]);
            Assert.Contains("Accept-Encoding", gzipResponse.Headers.Vary, StringComparer.OrdinalIgnoreCase);
            byte[] gzipBytes = await gzipResponse.Content.ReadAsByteArrayAsync();
            totalGzipBytes += gzipBytes.Length;

            using HttpRequestMessage brotliRequest = new(HttpMethod.Get, assetPath);
            brotliRequest.Headers.AcceptEncoding.ParseAdd("br");
            using HttpResponseMessage brotliResponse = await client.SendAsync(brotliRequest);
            Assert.Equal(HttpStatusCode.OK, brotliResponse.StatusCode);
            Assert.Equal(["br"], [.. brotliResponse.Content.Headers.ContentEncoding]);
            Assert.Contains("Accept-Encoding", brotliResponse.Headers.Vary, StringComparer.OrdinalIgnoreCase);
            byte[] brotliBytes = await brotliResponse.Content.ReadAsByteArrayAsync();
            totalBrotliBytes += brotliBytes.Length;

            if (string.Equals(assetPath, "/css/admin.css", StringComparison.Ordinal))
            {
                Assert.True(rawBytes.Length >= 45_000, $"Unexpected raw admin.css size: {rawBytes.Length}");
                Assert.True(gzipBytes.Length <= 15_000, $"Expected Gzip admin.css <= 15 KB, got {gzipBytes.Length} B");
                Assert.True(brotliBytes.Length <= 15_000, $"Expected Brotli admin.css <= 15 KB, got {brotliBytes.Length} B");
            }
        }

        Assert.True(totalRawBytes >= 120_000, $"Unexpected total raw size across 16 assets: {totalRawBytes} B");
        Assert.True(totalGzipBytes <= 40_000, $"Expected total Gzip size <= 40 KB across 16 assets, got {totalGzipBytes} B");
        Assert.True(totalBrotliBytes <= 40_000, $"Expected total Brotli size <= 40 KB across 16 assets, got {totalBrotliBytes} B");
    }

    [Theory]
    [InlineData("/css/admin.css?v=test-version-token", "public, max-age=31536000, immutable")]
    [InlineData("/js/admin.js?v=test-version-token", "public, max-age=31536000, immutable")]
    [InlineData("/lib/ck-tabs-webcomponent/index.esm.js?v=test-version-token", "public, max-age=31536000, immutable")]
    [InlineData("/css/admin.css", "no-cache")]
    [InlineData("/css/admin.css?v=", "no-cache")]
    [InlineData("/css/admin.css?v=%20", "no-cache")]
    [InlineData("/js/admin.js", "no-cache")]
    public async Task Should_SetVersionAwareCacheControl_When_ServingStaticAsset(
        string requestPath,
        string expectedCacheControl)
    {
        using HttpClient client = CreateHttpsClient();

        using HttpResponseMessage response = await client.GetAsync(requestPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string cacheControl = string.Join(", ", response.Headers.GetValues("Cache-Control"));
        Assert.Equal(expectedCacheControl, cacheControl);
    }

    [Theory]
    [InlineData("/css/shared.css?v=test-version-token")]
    [InlineData("/css/public.css?v=test-version-token")]
    public async Task Should_ServePublicStylesheetsAnonymouslyWithCompressionAndImmutableCache_When_Unauthenticated(
        string requestPath)
    {
        using HttpClient client = CreateHttpsClient("anonymous");

        using HttpRequestMessage request = new(HttpMethod.Get, requestPath);
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["br"], [.. response.Content.Headers.ContentEncoding]);
        Assert.Contains("Accept-Encoding", response.Headers.Vary, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(
            "public, max-age=31536000, immutable",
            string.Join(", ", response.Headers.GetValues("Cache-Control")));
    }

    [Theory]
    [InlineData("/Account/Login", "anonymous")]
    [InlineData("/Error", "anonymous")]
    [InlineData("/Admin", null)]
    public async Task Should_KeepDynamicHtmlUncompressed_When_AcceptEncodingIsSent(
        string pagePath,
        string? identity)
    {
        using HttpClient client = CreateHttpsClient(identity);

        using HttpRequestMessage request = new(HttpMethod.Get, pagePath);
        request.Headers.AcceptEncoding.ParseAdd("br, gzip");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    private static byte[] DecompressBrotli(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using BrotliStream brotli = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        brotli.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] DecompressGzip(byte[] compressed)
    {
        using MemoryStream input = new(compressed);
        using GZipStream gzip = new(input, CompressionMode.Decompress);
        using MemoryStream output = new();
        gzip.CopyTo(output);
        return output.ToArray();
    }
}
