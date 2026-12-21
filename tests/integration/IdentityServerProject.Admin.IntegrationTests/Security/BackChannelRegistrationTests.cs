using Duende.IdentityServer.Services;
using IdentityServerProject.Admin.IntegrationTests.Infrastructure;
using IdentityServerProject.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace IdentityServerProject.Admin.IntegrationTests.Security;

public class BackChannelRegistrationTests(AdminWebFactory factory) : IClassFixture<AdminWebFactory>
{
    [Fact]
    public void Should_UseValidationBeforeConnectingAndDisableRedirects_When_LogoutClient()
    {
        var probe = new HandlerProbe();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IHttpMessageHandlerBuilderFilter>(probe)));
        using var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IBackChannelLogoutHttpClient>();
        Assert.True(probe.SawValidationHandler);
        var sockets = Assert.IsType<SocketsHttpHandler>(probe.Transport);
        Assert.NotNull(sockets.ConnectCallback);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.False(sockets.UseProxy);
    }

    private sealed class HandlerProbe : IHttpMessageHandlerBuilderFilter
    {
        public bool SawValidationHandler { get; private set; }
        public HttpMessageHandler? Transport { get; private set; }

        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            if (!builder.AdditionalHandlers.OfType<BackChannelLogoutRequestValidationHandler>().Any()) return;
            SawValidationHandler = true;
            Transport = builder.PrimaryHandler;
        };
    }
}
