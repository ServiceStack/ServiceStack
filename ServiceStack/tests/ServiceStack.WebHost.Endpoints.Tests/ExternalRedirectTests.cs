using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Funq;
using NUnit.Framework;
using ServiceStack.Auth;

namespace ServiceStack.WebHost.Endpoints.Tests;

[Route("/test-local-redirect")]
public class TestLocalRedirect : IGet, IReturn<string>
{
    public string Url { get; set; }
}

public class ExternalRedirectServices : Service
{
    public object Any(TestLocalRedirect request) => this.LocalRedirect(request.Url);
}

public class ExternalRedirectTests
{
    class AppHost() : AppSelfHostBase(nameof(ExternalRedirectTests), typeof(ExternalRedirectServices).Assembly)
    {
        public override void Configure(Container container)
        {
            Plugins.Add(new AuthFeature(() => new AuthUserSession(), [new CredentialsAuthProvider()]));
        }
    }

    // Without a trailing slash, as returned by GetBaseUrl()
    static readonly string BaseUrl = Config.ListeningOn.TrimEnd('/');

    readonly ServiceStackHost appHost = new AppHost()
        .Init()
        .Start(Config.ListeningOn);

    readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false });

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        client.Dispose();
        appHost.Dispose();
    }

    // URLs browsers resolve to a different website, or that could if they're changed before redirecting
    static readonly string[] ExternalUrls =
    [
        "https://evil.example/x",
        "//evil.example",
        " //evil.example",
        "/\\evil.example",
        "\\\\evil.example",
        "\\/evil.example",
        "/\\/evil.example",
        "/\t/evil.example",
        "/\n/evil.example",
        "\u0001//evil.example",
        "https:evil.example",
        "https:/evil.example",
        "https:\\\\evil.example",
        "javascript:alert(1)",
        "~//evil.example",
        BaseUrl + ".evil.example/x",
        BaseUrl + "@evil.example/x",
        BaseUrl + "0/x",
    ];

    static readonly string[] LocalUrls =
    [
        "/",
        "/dashboard",
        "/dashboard?tab=1&at=10:30#top",
        "/search?q=a\\b",
        "/path/with:colon",
        "dashboard",
        "?tab=1",
        "#top",
        BaseUrl,
        BaseUrl + "/",
        BaseUrl + "/dashboard?tab=1",
        BaseUrl + "?tab=1",
        BaseUrl + "#top",
    ];

    async Task<HttpResponseMessage> GetHtmlAsync(string path, string param, string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}{path}?{param}={Uri.EscapeDataString(url)}");
        req.Headers.Add("Accept", "text/html");
        return await client.SendAsync(req);
    }

    static string Location(HttpResponseMessage res) => 
        res.Headers.TryGetValues("Location", out var values) ? string.Join(",", values) : null;

    static void AssertLocal(HttpResponseMessage res, string url)
    {
        var baseUri = new Uri(BaseUrl);
        var actual = new Uri(baseUri, Location(res));
        var expected = new Uri(baseUri, url);
        Assert.That(actual.GetLeftPart(UriPartial.Path), Is.EqualTo(expected.GetLeftPart(UriPartial.Path)));
        Assert.That(actual.Query, Does.StartWith(expected.Query));
    }

    [TestCaseSource(nameof(ExternalUrls))]
    public async Task Logout_does_not_redirect_to_external_url(string url)
    {
        foreach (var param in new[] { "continue", "ReturnUrl" })
        {
            var res = await GetHtmlAsync("/auth/logout", param, url);
            Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest), $"{param} redirected to {Location(res)}");
            Assert.That(Location(res), Is.Null);
        }
    }

    [TestCaseSource(nameof(LocalUrls))]
    public async Task Logout_redirects_to_local_url(string url)
    {
        var res = await GetHtmlAsync("/auth/logout", "continue", url);
        Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        AssertLocal(res, url);
    }

    [TestCaseSource(nameof(ExternalUrls))]
    public async Task LocalRedirect_uses_BaseUrl_for_external_url(string url)
    {
        var res = await GetHtmlAsync("/test-local-redirect", "url", url);
        Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        Assert.That(Location(res).TrimEnd('/'), Is.EqualTo(BaseUrl));
    }

    [TestCaseSource(nameof(LocalUrls))]
    public async Task LocalRedirect_redirects_to_local_url(string url)
    {
        var res = await GetHtmlAsync("/test-local-redirect", "url", url);
        Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        AssertLocal(res, url);
    }
}
