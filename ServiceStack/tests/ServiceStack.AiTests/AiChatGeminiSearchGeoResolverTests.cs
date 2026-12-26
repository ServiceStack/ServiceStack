#nullable enable
using System.Net;
using NUnit.Framework;
using ServiceStack.AI;

namespace ServiceStack.AiTests;

public class AiChatGeminiSearchGeoResolverTests
{
    const string FreeJson = """
        {"ip":"8.8.8.8","location":{"continent":"NA","continent_name":"North America","country":"US",
        "country_name":"United States","timezone":"America/Chicago"},"asn":{"asn":15169,"name":"Google LLC"}}
        """;

    const string PaidJson = """
        {"ip":"8.8.8.8","location":{"continent":"NA","country":"US","country_name":"United States",
        "timezone":"America/Los_Angeles","region":"California","region_code":"US-CA","city":"Mountain View",
        "postal_code":"94040","latitude":37.38605,"longitude":-122.08385},"asn":{"asn":15169,"name":"Google LLC"}}
        """;

    const string ReservedJson = """
        {"ip":"100.64.0.1","is_bogon":true,"location":{"continent":"","country":"","country_name":"","timezone":""},
        "asn":{"asn":0,"name":""}}
        """;

    [Test]
    public async Task InternetData_populates_country_and_network_without_a_paid_plan()
    {
        var http = new FakeHttp(FreeJson);
        var geo = await new InternetDataGeminiSearchGeoResolver(http).ResolveAsync("8.8.8.8");

        Assert.That(http.Requests.Single().RequestUri!.AbsoluteUri, Is.EqualTo("https://api.internetdata.io/8.8.8.8"));
        Assert.That(http.Requests.Single().Headers.Authorization, Is.Null);
        Assert.That(geo!.Asn, Is.EqualTo(15169));
        Assert.That(geo.Organization, Is.EqualTo("Google LLC"));
        Assert.That(geo.ContinentCode, Is.EqualTo("NA"));
        Assert.That(geo.CountryCode, Is.EqualTo("US"));
        Assert.That(geo.CountryName, Is.EqualTo("United States"));
        Assert.That(geo.TimeZone, Is.EqualTo("America/Chicago"));
        Assert.That(geo.RegionCode, Is.Null);
        Assert.That(geo.City, Is.Null);
        Assert.That(geo.Latitude, Is.Null);
    }

    [Test]
    public async Task InternetData_populates_city_with_a_paid_plan_and_sends_key_in_header()
    {
        var http = new FakeHttp(PaidJson);
        var geo = await new InternetDataGeminiSearchGeoResolver(http, "a-key").ResolveAsync("8.8.8.8");

        var request = http.Requests.Single();
        Assert.That(request.Headers.Authorization!.ToString(), Is.EqualTo("Bearer a-key"));
        Assert.That(request.RequestUri!.Query, Is.Empty);
        Assert.That(geo!.RegionCode, Is.EqualTo("CA"));
        Assert.That(geo.RegionName, Is.EqualTo("California"));
        Assert.That(geo.City, Is.EqualTo("Mountain View"));
        Assert.That(geo.PostalCode, Is.EqualTo("94040"));
        Assert.That(geo.Latitude, Is.EqualTo(37.38605));
        Assert.That(geo.Longitude, Is.EqualTo(-122.08385));
    }

    [Test]
    public async Task InternetData_returns_null_for_a_reserved_address()
    {
        var geo = await new InternetDataGeminiSearchGeoResolver(new FakeHttp(ReservedJson)).ResolveAsync("100.64.0.1");

        Assert.That(geo, Is.Null);
    }

    [Test]
    public void InternetData_throws_when_the_key_is_refused()
    {
        var http = new FakeHttp("""{"error":"invalid API key"}""", HttpStatusCode.Unauthorized);

        Assert.ThrowsAsync<HttpRequestException>(async () =>
            await new InternetDataGeminiSearchGeoResolver(http, "bad").ResolveAsync("8.8.8.8"));
    }

    class FakeHttp(string json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler, IHttpClientFactory
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
        }
    }
}
