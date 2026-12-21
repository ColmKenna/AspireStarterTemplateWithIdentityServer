using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace IdentityServerProject.Admin.UnitTests.Infrastructure;

public sealed class SecurityHeadersMiddlewareTests
{
    [Fact]
    public async Task UseDefaultSecurityHeaders_AppendsDefaultHeadersAndInvokesNext()
    {
        ApplicationBuilder app = new(new ServiceCollection().BuildServiceProvider());
        bool nextInvoked = false;

        app.UseDefaultSecurityHeaders();
        app.Run(_ =>
        {
            nextInvoked = true;
            return Task.CompletedTask;
        });

        DefaultHttpContext context = new();
        await app.Build()(context);

        Assert.True(nextInvoked);
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.Equal("SAMEORIGIN", context.Response.Headers["X-Frame-Options"].ToString());
        Assert.Equal("strict-origin-when-cross-origin", context.Response.Headers["Referrer-Policy"].ToString());
    }

    [Fact]
    public async Task UseDefaultSecurityHeaders_OmitsFrameOptionsAndInvokesNext_WhenIncludeFrameOptionsIsFalse()
    {
        ApplicationBuilder app = new(new ServiceCollection().BuildServiceProvider());
        bool nextInvoked = false;

        app.UseDefaultSecurityHeaders(includeFrameOptions: false);
        app.Run(_ =>
        {
            nextInvoked = true;
            return Task.CompletedTask;
        });

        DefaultHttpContext context = new();
        await app.Build()(context);

        Assert.True(nextInvoked);
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.False(context.Response.Headers.ContainsKey("X-Frame-Options"));
        Assert.Equal("strict-origin-when-cross-origin", context.Response.Headers["Referrer-Policy"].ToString());
    }

    [Fact]
    public void UseDefaultSecurityHeaders_ThrowsArgumentNullException_WhenAppIsNull()
    {
        IApplicationBuilder app = null!;

        Assert.Throws<ArgumentNullException>(() => app.UseDefaultSecurityHeaders());
    }

    [Fact]
    public async Task UseDefaultSecurityHeaders_AppendsWithoutOverwritingExistingHeaderValues()
    {
        ApplicationBuilder app = new(new ServiceCollection().BuildServiceProvider());

        app.UseDefaultSecurityHeaders();
        app.Run(_ => Task.CompletedTask);

        DefaultHttpContext context = new();
        context.Response.Headers.Append("Referrer-Policy", "no-referrer");

        await app.Build()(context);

        Assert.Equal<string?>(
            ["no-referrer", "strict-origin-when-cross-origin"],
            context.Response.Headers["Referrer-Policy"].ToArray().AsEnumerable());
    }
}
