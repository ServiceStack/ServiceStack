#nullable enable

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging;
using NUnit.Framework;

namespace ServiceStack.Extensions.Tests;

[Restrict(RequestAttributes.InProcess)]
public class RestrictInProcess : IGet, IReturn<StringResponse> {}
[Restrict(InternalOnly = true)]
public class RestrictInternal : IGet, IReturn<StringResponse> {}
[Restrict(LocalhostOnly = true)]
public class RestrictLocalhost : IGet, IReturn<StringResponse> {}
[Restrict(ExternalOnly = true)]
public class RestrictExternal : IGet, IReturn<StringResponse> {}
[Restrict(RequestAttributes.HttpGet)]
public class RestrictVerb : IGet, IReturn<StringResponse> {}
[Restrict(VisibilityTo = RequestAttributes.None)]
public class RestrictVisibility : IGet, IReturn<StringResponse> {}
public class RestrictViaGateway : IGet, IReturn<StringResponse> {}

public class RestrictUnknownAddressServices : Service
{
    private static StringResponse Ok => new() { Result = "OK" };
    public object Get(RestrictInProcess request) => Ok;
    public object Get(RestrictInternal request) => Ok;
    public object Get(RestrictLocalhost request) => Ok;
    public object Get(RestrictExternal request) => Ok;
    public object Get(RestrictVerb request) => Ok;
    public object Get(RestrictVisibility request) => Ok;
    public async Task<object> Get(RestrictViaGateway request) => await Gateway.SendAsync(new RestrictInProcess());
}

/// <summary>
/// Requests over a Unix socket don't have a remote IP Address
/// </summary>
[TestFixture(true)]
[TestFixture(false)]
[NonParallelizable]
public class RestrictUnknownAddressTests(bool useEndpoints)
{
    private const string BaseUrl = "http://localhost:20051";
    private readonly string socketPath = Path.Combine(Path.GetTempPath(), $"ss{Guid.NewGuid().ToString("N")[..8]}.sock");
    private WebApplication app = null!;
    private HttpClient socketClient = null!;
    private HttpClient tcpClient = null!;

    class AppHost() : AppHostBase(nameof(RestrictUnknownAddressTests), typeof(RestrictUnknownAddressServices).Assembly);

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => {
            options.ListenUnixSocket(socketPath);
            options.ListenLocalhost(20051);
        });
        if (useEndpoints)
            builder.Services.AddServiceStack(typeof(RestrictUnknownAddressServices).Assembly);

        app = builder.Build();
        app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor });
        if (useEndpoints)
            app.UseServiceStack(new AppHost(), options => options.MapEndpoints());
        else
            app.UseServiceStack(new AppHost());
        await app.StartAsync();

        tcpClient = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        socketClient = new HttpClient(new SocketsHttpHandler {
            ConnectCallback = async (_, token) => {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), token);
                return new NetworkStream(socket, ownsSocket: true);
            }
        }) { BaseAddress = new Uri(BaseUrl) };
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        socketClient?.Dispose();
        tcpClient?.Dispose();
        HostContext.AppHost?.Dispose();
        if (app != null)
            await app.DisposeAsync();
        File.Delete(socketPath);
    }

    [TestCase(nameof(RestrictInProcess), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictInternal), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictLocalhost), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictExternal), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictVerb), HttpStatusCode.OK)]
    [TestCase(nameof(RestrictVisibility), HttpStatusCode.OK)]
    [TestCase(nameof(RestrictViaGateway), HttpStatusCode.OK)]
    public async Task Request_without_IP_Address(string api, HttpStatusCode expected)
    {
        var response = await socketClient.GetAsync($"/api/{api}");
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    [TestCase(nameof(RestrictInternal), "8.8.8.8", HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictExternal), "8.8.8.8", HttpStatusCode.OK)]
    [TestCase(nameof(RestrictInternal), "127.0.0.1", HttpStatusCode.OK)]
    public async Task Request_with_forwarded_IP_Address(string api, string ip, HttpStatusCode expected)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/api/{api}");
        request.Headers.Add("X-Forwarded-For", ip);
        var response = await socketClient.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }

    [TestCase(nameof(RestrictInProcess), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictInternal), HttpStatusCode.OK)]
    [TestCase(nameof(RestrictLocalhost), HttpStatusCode.OK)]
    [TestCase(nameof(RestrictExternal), HttpStatusCode.Forbidden)]
    [TestCase(nameof(RestrictViaGateway), HttpStatusCode.OK)]
    public async Task Request_from_localhost(string api, HttpStatusCode expected)
    {
        var response = await tcpClient.GetAsync($"/api/{api}");
        Assert.That(response.StatusCode, Is.EqualTo(expected), await response.Content.ReadAsStringAsync());
    }
}
