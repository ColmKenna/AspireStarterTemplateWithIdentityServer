using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;

namespace Microsoft.Extensions.Hosting;

/// <summary>
///     Opt-in static asset response compression and versioned cache-control middleware helpers
///     for Razor Pages hosts.
/// </summary>
public static class StaticAssetExtensions
{
    private const string ImmutableCacheControl = "public, max-age=31536000, immutable";
    private const string NoCacheControl = "no-cache";

    /// <summary>
    ///     Registers Brotli and Gzip response compression configured for static assets over HTTPS.
    /// </summary>
    public static TBuilder AddStaticAssetCompression<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(["text/javascript", "image/svg+xml"]);
        });

        builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
            options.Level = CompressionLevel.Optimal);

        builder.Services.Configure<GzipCompressionProviderOptions>(options =>
            options.Level = CompressionLevel.Optimal);

        return builder;
    }

    /// <summary>
    ///     Enables response compression strictly for static asset paths (<c>/css</c>, <c>/js</c>, <c>/lib</c>)
    ///     and serves static files with immutable caching when a non-empty <c>v</c> query parameter is present.
    /// </summary>
    public static WebApplication UseCompressedStaticAssets(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseWhen(
            static context => IsStaticAssetPath(context.Request.Path),
            static branch => branch.UseResponseCompression());

        StaticFileOptions staticFileOptions = new()
        {
            OnPrepareResponse = static context =>
            {
                bool hasVersionToken =
                    context.Context.Request.Query.TryGetValue("v", out StringValues version) &&
                    version.Any(static value => !string.IsNullOrWhiteSpace(value));

                context.Context.Response.Headers.CacheControl = hasVersionToken
                    ? ImmutableCacheControl
                    : NoCacheControl;
            }
        };

        app.UseStaticFiles(staticFileOptions);

        return app;
    }

    private static bool IsStaticAssetPath(PathString path) =>
        path.StartsWithSegments("/css", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/js", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/lib", StringComparison.OrdinalIgnoreCase);
}
