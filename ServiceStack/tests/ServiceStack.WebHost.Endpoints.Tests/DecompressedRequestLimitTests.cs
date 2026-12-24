#if NETCORE
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Funq;
using NUnit.Framework;
using ServiceStack.Host;
using ServiceStack.Text;
using ServiceStack.Web;

namespace ServiceStack.WebHost.Endpoints.Tests;

[Route("/decompress-limit")]
public class DecompressLimit : IReturn<DecompressLimitResponse>
{
    public string Name { get; set; }
}

[SystemJson(UseSystemJson.Request)]
[Route("/decompress-limit/system-json")]
public class DecompressLimitSystemJson : IReturn<DecompressLimitResponse>
{
    public string Name { get; set; }
}

[ValidateIsAuthenticated]
[Route("/decompress-limit/secure")]
public class DecompressLimitSecure : IReturn<DecompressLimitResponse>
{
    public string Name { get; set; }
}

[Route("/decompress-limit/stream")]
public class DecompressLimitStream : IRequiresRequestStream, IReturn<DecompressLimitResponse>
{
    public bool Sync { get; set; }
    public bool IgnoreBody { get; set; }
    public Stream RequestStream { get; set; }
}

[Route("/decompress-limit/raw")]
public class DecompressLimitRaw : IRequiresRequestStream, IReturn<DecompressLimitResponse>
{
    public Stream RequestStream { get; set; }
}

public class DecompressLimitResponse
{
    public int Length { get; set; }
    public ResponseStatus ResponseStatus { get; set; }
}

public class DecompressLimitServices : Service
{
    public object Any(DecompressLimit request) => new DecompressLimitResponse { Length = request.Name.Length };
    public object Any(DecompressLimitSystemJson request) => new DecompressLimitResponse { Length = request.Name.Length };
    public object Any(DecompressLimitSecure request) => new DecompressLimitResponse { Length = request.Name.Length };

    public async Task<object> Any(DecompressLimitStream request)
    {
        if (request.IgnoreBody)
            return new DecompressLimitResponse();
        if (request.Sync)
        {
            Request.AllowSyncIO();
            return new DecompressLimitResponse { Length = request.RequestStream.ReadFully().Length };
        }
        return new DecompressLimitResponse { Length = (await request.RequestStream.ReadFullyAsync()).Length };
    }

    public async Task<object> Any(DecompressLimitRaw request) =>
        new DecompressLimitResponse { Length = (await Request.GetRawBodyAsync()).Length };
}

[TestFixture(false)]
[TestFixture(true)] // buffers all Request Bodies and reads them again to log them
public class DecompressedRequestLimitTests(bool trackRequestBody)
{
    private const int MaxBytes = 100_000;

    class AppHost(bool trackRequestBody) : AppSelfHostBase(nameof(DecompressedRequestLimitTests), typeof(DecompressLimitServices).Assembly)
    {
        public override void Configure(Container container)
        {
            SetConfig(new HostConfig { MaxDecompressedRequestBodySize = MaxBytes });
            PreRequestFilters.Add((req, res) =>
            {
                if (req.QueryString["buffered"] != null)
                    req.UseBufferedStream = true;
            });
            if (trackRequestBody)
                Plugins.Add(new RequestLogsFeature { EnableRequestBodyTracking = true });
        }
    }

    private ServiceStackHost appHost;
    private HttpClient client;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        appHost = new AppHost(trackRequestBody).Init().Start(Config.ListeningOn);
        client = new HttpClient { BaseAddress = new Uri(Config.ListeningOn) };
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        client?.Dispose();
        appHost?.Dispose();
    }

    [TearDown]
    public void TearDown() => HostContext.Config.MaxDecompressedRequestBodySize = MaxBytes;

    static string JsonOfSize(int bytes)
    {
        const string empty = "{\"Name\":\"\"}";
        return "{\"Name\":\"" + new string('a', bytes - empty.Length) + "\"}";
    }

    async Task<(HttpStatusCode Status, string Body)> SendAsync(string path, string encoding, string body, string contentType = MimeTypes.Json)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        using var content = new ByteArrayContent(encoding != null
            ? StreamCompressors.GetRequired(encoding).Compress(bytes)
            : bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        if (encoding != null)
            content.Headers.ContentEncoding.Add(encoding);
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MimeTypes.Json));
        using var res = await client.SendAsync(req);
        return (res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    static void AssertTooLarge((HttpStatusCode Status, string Body) res)
    {
        Assert.That(res.Status, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge), res.Body);
        Assert.That(res.Body, Does.Contain(nameof(HttpStatusCode.RequestEntityTooLarge)));
    }

    [Test]
    public void Has_default_limit()
    {
        Assert.That(HostConfig.NewInstance().MaxDecompressedRequestBodySize, Is.EqualTo(30_000_000));

        var instance = HostConfig.Instance;
        var hold = instance.MaxDecompressedRequestBodySize;
        try
        {
            instance.MaxDecompressedRequestBodySize = 123;
            Assert.That(new HostConfig().MaxDecompressedRequestBodySize, Is.EqualTo(123));
        }
        finally
        {
            instance.MaxDecompressedRequestBodySize = hold;
        }
    }

    [Test]
    public async Task Allows_at_limit_and_rejects_over_limit(
        [Values("gzip", "deflate", "br")] string encoding,
        [Values("decompress-limit", "decompress-limit/system-json", "json/reply/DecompressLimit",
            "decompress-limit/stream", "decompress-limit/stream?sync=true",
            "decompress-limit/raw?buffered=1", "decompress-limit?buffered=1")] string path)
    {
        var res = await SendAsync(path, encoding, JsonOfSize(MaxBytes));
        Assert.That(res.Status, Is.EqualTo(HttpStatusCode.OK), res.Body);

        AssertTooLarge(await SendAsync(path, encoding, JsonOfSize(MaxBytes + 1)));
    }

    [Test]
    public async Task Rejects_before_authentication()
    {
        Assert.That((await SendAsync("decompress-limit/secure", "br", JsonOfSize(100))).Status, Is.EqualTo(HttpStatusCode.Unauthorized));
        AssertTooLarge(await SendAsync("decompress-limit/secure", "br", JsonOfSize(MaxBytes + 1)));
    }

    [TestCase(MimeTypes.Xml)]
    [TestCase(MimeTypes.Jsv)]
    [TestCase(MimeTypes.Csv)]
    public async Task Rejects_other_content_types(string contentType)
    {
        var name = new string('a', MaxBytes);
        var body = contentType switch {
            MimeTypes.Xml => new DecompressLimit { Name = name }.ToXml(),
            MimeTypes.Jsv => new DecompressLimit { Name = name }.ToJsv(),
            _ => "Name\n" + name + "\n",
        };
        AssertTooLarge(await SendAsync("decompress-limit", "gzip", body, contentType));
    }

    [Test]
    public async Task Does_not_limit_uncompressed_requests()
    {
        var res = await SendAsync("decompress-limit", null, JsonOfSize(MaxBytes * 2));
        Assert.That(res.Status, Is.EqualTo(HttpStatusCode.OK), res.Body);
    }

    [Test]
    public async Task Null_removes_limit()
    {
        HostContext.Config.MaxDecompressedRequestBodySize = null;
        var res = await SendAsync("decompress-limit", "gzip", JsonOfSize(MaxBytes * 2));
        Assert.That(res.Status, Is.EqualTo(HttpStatusCode.OK), res.Body);
    }

    [Test]
    public async Task Never_returns_more_than_limit([Values] bool sync)
    {
        var req = new BasicRequest();
        req.Headers[HttpHeaders.ContentEncoding] = CompressionTypes.GZip;
        var source = new MemoryStream(GZipCompressor.Instance.Compress(new byte[MaxBytes * 10]));
        await using var stream = req.GetInputStream(source);

        var buffer = new byte[MaxBytes * 10];
        var total = 0;
        HttpError error = null;
        try
        {
            int read;
            while ((read = sync ? stream.Read(buffer, 0, buffer.Length) : await stream.ReadAsync(buffer)) > 0)
                total += read;
        }
        catch (HttpError e)
        {
            error = e;
        }
        Assert.That(error?.StatusCode, Is.EqualTo(HttpStatusCode.RequestEntityTooLarge));
        Assert.That(total, Is.LessThanOrEqualTo(MaxBytes));
    }

    [Test]
    public async Task Can_log_requests_with_unread_body_over_limit()
    {
        if (!trackRequestBody)
            Assert.Ignore("Requires RequestLogsFeature");

        var res = await SendAsync("decompress-limit/stream?ignoreBody=true", "gzip", JsonOfSize(MaxBytes + 1));
        Assert.That(res.Status, Is.EqualTo(HttpStatusCode.OK), res.Body);
        var logger = appHost.GetPlugin<RequestLogsFeature>().RequestLogger;
        var entry = logger.GetLatestLogs(null).FirstOrDefault(x => x.AbsoluteUri?.Contains("ignoreBody=true") == true);
        Assert.That(entry, Is.Not.Null);
        Assert.That(entry.RequestBody, Does.Contain("exceeds the maximum size"));
    }
}
#endif
