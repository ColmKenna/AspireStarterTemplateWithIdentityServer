using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;

namespace IdentityServerProject.Admin.IntegrationTests.Infrastructure;

internal static class HtmlTestHelpers
{
    internal static async Task<IDocument> GetDocumentAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return await context.OpenAsync(req => req.Content(content));
    }

    internal static async Task<(string Token, string Cookie)> ExtractAntiForgeryTokenAndCookieAsync(
        HttpClient httpClient, string pageUrl)
    {
        using HttpResponseMessage response = await httpClient.GetAsync(pageUrl);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        var tokenInput = document.QuerySelector("input[name='__RequestVerificationToken']") as IHtmlInputElement;
        Assert.NotNull(tokenInput);

        string token = tokenInput.Value;
        Assert.False(string.IsNullOrWhiteSpace(token));

        IEnumerable<string> cookies = response.Headers.GetValues("Set-Cookie");
        string? cookie = cookies.FirstOrDefault(c => c.StartsWith(".AspNetCore.Antiforgery", StringComparison.Ordinal));
        Assert.NotNull(cookie);

        return (token, cookie.Split(';')[0]);
    }

    internal static HttpRequestMessage CreatePostWithAntiforgery(string url, string cookie, HttpContent content)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Add("Cookie", cookie);
        return request;
    }
}
