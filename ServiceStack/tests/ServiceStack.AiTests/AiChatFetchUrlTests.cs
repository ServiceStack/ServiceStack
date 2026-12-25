#nullable enable
using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceStack.AI;

namespace ServiceStack.AiTests;

public class AiChatFetchUrlTests
{
    const string Secret = "INTERNAL_MARKER";
    HttpListener listener = null!;
    int port;
    ChatFeature feature = null!;
    readonly ConcurrentQueue<string> requests = new();
    readonly ConcurrentQueue<string?> cookies = new();

    [SetUp]
    public void SetUp()
    {
        requests.Clear();
        cookies.Clear();
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        _ = Task.Run(ServeAsync);

        feature = new ChatFeature();
        var ext = new CoreToolsExtension { Ctx = new ExtensionContext(feature, "core_tools") };
        ext.Install(ext.Ctx);
    }

    [TearDown]
    public void TearDown() => listener.Close();

    async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var ctx = await listener.GetContextAsync();
                requests.Enqueue(ctx.Request.Url!.AbsolutePath);
                cookies.Enqueue(ctx.Request.Headers["Cookie"]);
                if (ctx.Request.Url.AbsolutePath == "/redirect")
                {
                    ctx.Response.Redirect($"http://localhost:{port}/secret");
                }
                else
                {
                    ctx.Response.AddHeader("Set-Cookie", "sid=1; path=/");
                    ctx.Response.ContentType = "text/plain";
                    ctx.Response.OutputStream.Write(Encoding.UTF8.GetBytes(Secret));
                }
                ctx.Response.Close();
            }
        }
        catch (Exception) { /* listener closed */ }
    }

    async Task<string> FetchAsync(string url) =>
        (string)(await feature.Tools.GetTool("fetch_url")!.Handler(new JsonObject { ["url"] = url }, new ChatContext { User = "alice" }))!;

    [TestCase("http://127.0.0.1:{0}/secret")]
    [TestCase("http://localhost:{0}/secret")]
    [TestCase("http://2130706433:{0}/secret")]
    [TestCase("http://0x7f.1:{0}/secret")]
    [TestCase("http://[::ffff:127.0.0.1]:{0}/secret")]
    public async Task Does_not_fetch_local_addresses(string url)
    {
        var result = await FetchAsync(string.Format(url, port));

        Assert.That(requests, Is.Empty);
        Assert.That(result, Does.StartWith("Error fetching URL").And.Contain("not a public address"));
    }

    [TestCase("http://[::1]/")]
    [TestCase("http://10.0.0.1/")]
    [TestCase("http://172.16.0.1/")]
    [TestCase("http://192.168.0.1/")]
    [TestCase("http://100.64.0.1/")]
    [TestCase("http://169.254.169.254/latest/meta-data/")]
    [TestCase("http://[fd00:ec2::254]/latest/meta-data/")]
    public async Task Does_not_fetch_private_addresses(string url)
    {
        Assert.That(await FetchAsync(url), Does.Contain("not a public address"));
    }

    [Test]
    public async Task Does_not_fetch_unspecified_address()
    {
        // rejected by .NET with its own error
        Assert.That(await FetchAsync($"http://0.0.0.0:{port}/secret"), Does.StartWith("Error fetching URL"));
        Assert.That(requests, Is.Empty);
    }

    [Test]
    public async Task Can_allow_a_private_host()
    {
        feature.Tools.AllowPrivateAddress = (host, ip) => host == "localhost" && IPAddress.IsLoopback(ip);

        Assert.That(await FetchAsync($"http://localhost:{port}/secret"), Is.EqualTo(Secret));
        Assert.That(await FetchAsync($"http://127.0.0.1:{port}/secret"), Does.Contain("not a public address"));
    }

    [Test]
    public async Task Does_not_follow_redirects_to_private_addresses()
    {
        feature.Tools.AllowPrivateAddress = (host, ip) => host == "127.0.0.1";

        var result = await FetchAsync($"http://127.0.0.1:{port}/redirect");

        Assert.That(requests, Is.EqualTo(new[] { "/redirect" }));
        Assert.That(result, Does.Contain("not a public address"));
    }

    [Test]
    public async Task Does_not_share_cookies_between_requests()
    {
        feature.Tools.AllowPrivateAddress = (host, ip) => true;

        await FetchAsync($"http://localhost:{port}/a");
        await FetchAsync($"http://localhost:{port}/b");

        Assert.That(cookies, Is.EqualTo(new string?[] { null, null }));
    }
}
