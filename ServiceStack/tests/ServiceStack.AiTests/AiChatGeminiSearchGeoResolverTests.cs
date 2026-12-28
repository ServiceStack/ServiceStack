#nullable enable
using System.Net;
using System.Text.Json.Nodes;
using NUnit.Framework;
using ServiceStack.AI;

namespace ServiceStack.AiTests;

public class AiChatGeminiSearchGeoResolverTests
{
    [Test]
    public async Task ConfigureRequest_can_send_an_api_key_in_a_header()
    {
        var http = new FakeHttp("""{"country":"US"}""");

        var geo = await new ApiKeyResolver(http, "a-key").ResolveAsync("8.8.8.8");

        var request = http.Requests.Single();
        Assert.That(request.Headers.Authorization!.ToString(), Is.EqualTo("Bearer a-key"));
        Assert.That(request.Headers.UserAgent.ToString(), Is.EqualTo("ServiceStack.AI.Chat/1.0"));
        Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo("https://geo.example.org/8.8.8.8"));
        Assert.That(geo!.CountryCode, Is.EqualTo("US"));
    }

    class ApiKeyResolver(IHttpClientFactory httpClientFactory, string apiKey)
        : GeminiSearchGeoResolverBase(httpClientFactory)
    {
        protected override string GetRequestUrl(string ipAddress) => $"https://geo.example.org/{ipAddress}";

        protected override void ConfigureRequest(HttpRequestMessage request) =>
            request.Headers.Authorization = new("Bearer", apiKey);

        protected override GeminiSearchGeo ParseResponse(JsonObject json) =>
            new() { CountryCode = json.GetString("country") };
    }

    class FakeHttp(string json) : HttpMessageHandler, IHttpClientFactory
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}
