using Duende.AccessTokenManagement.OpenIdConnect;
using Sales.Web.Services;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddStaticAssetCompression();
builder.AddOidcClientAuthentication("sales-web", "Sales.Web.Auth");

builder.Services.AddMemoryCache();

builder.Services.AddHttpClient<SalesPublicApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://sales-api");
});

builder.Services.AddHttpClient<SalesAuthorizedApiClient>(client =>
{
    client.BaseAddress = new Uri("https+http://sales-api");
})
.AddUserAccessTokenHandler();

builder.Services.AddRazorPages();

WebApplication app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
    app.UseHsts();
}

app.UseDefaultSecurityHeaders();

app.UseHttpsRedirection();
app.UseCompressedStaticAssets();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapDefaultEndpoints();

app.Run();

namespace Sales.Web
{
    /// <summary>
    ///     Assembly marker type for <c>WebApplicationFactory&lt;SalesWebEntryPoint&gt;</c>.
    /// </summary>
    public sealed class SalesWebEntryPoint;
}
