#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.Host.Handlers;

namespace ServiceStack.Extensions.Tests;

public class QueryUnknownApis : IGet, IReturn<StringResponse> {}
[Restrict(VisibilityTo = RequestAttributes.None)]
public class HiddenUnknownApis : IGet, IReturn<StringResponse> {}
public class UnknownApiServices : Service
{
    public object Get(QueryUnknownApis request) => new StringResponse { Result = "OK" };
    public object Get(HiddenUnknownApis request) => new StringResponse { Result = "OK" };
}

[ApiController]
public class UnknownApiController : ControllerBase
{
    [HttpGet("/api/unknown-controller")]
    public string Get() => "controller";
}

/// <summary>
/// Unknown /api/{Request} APIs should return an API error instead of the App's fallback page
/// </summary>
[NonParallelizable]
public class UnknownApiTests
{
    private const string BaseUrl = "http://localhost:20052";
    private static readonly string[] Verbs = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    class AppHost() : AppHostBase(nameof(UnknownApiTests), typeof(UnknownApiServices).Assembly)
    {
        public override void Configure()
        {
            CatchAllHandlers.Add(req => req.PathInfo == "/api/unknown-catchall"
                ? new CustomResponseHandler((_, _) => "catchall")
                : null);
        }
    }

    record Result(int Status, string? ContentType, string Body, string Allow);

    static async Task RunAsync(Func<Func<string, string, Task<Result>>, Task> test,
        string environment = "Development", bool disable = false, bool force = true, bool spaFallback = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(UnknownApiController).Assembly);
        builder.Services.AddServiceStack(typeof(UnknownApiServices).Assembly);
        if (disable)
            builder.Services.ConfigurePlugin<PredefinedRoutesFeature>(x => x.DisableUnknownApiRoute = true);

        var app = builder.Build();
        try
        {
            app.MapGet("/api/unknown-minimal", () => "minimal");
            app.MapGet("/api/unknown-nested/{id}", (string id) => id);
            app.MapControllers();
            app.UseServiceStack(new AppHost(), options => options.MapEndpoints(force:force));
            if (spaFallback)
                app.MapFallback(async ctx => {
                    ctx.Response.ContentType = "text/html";
                    await ctx.Response.WriteAsync("<html>");
                });
            await app.StartAsync(BaseUrl);

            using var client = new HttpClient();
            await test(async (method, path) => {
                using var req = new HttpRequestMessage(new HttpMethod(method), BaseUrl + path);
                if (method is "POST" or "PUT" or "PATCH")
                    req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using var res = await client.SendAsync(req);
                return new Result((int)res.StatusCode, res.Content.Headers.ContentType?.MediaType,
                    await res.Content.ReadAsStringAsync(), string.Join(",", res.Content.Headers.Allow));
            });
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    static string? Error(Result r)
    {
        Assert.That(r.ContentType, Is.EqualTo("application/json"), r.Body);
        var status = r.Body.FromJson<ErrorResponse>().ResponseStatus;
        Assert.That(status.ErrorCode, Is.EqualTo("NotFound"));
        return status.Message;
    }

    [Test]
    public Task Unknown_APIs_return_404_with_similar_API_in_Development() => RunAsync(async send => {
        foreach (var verb in Verbs)
        {
            var r = await send(verb, "/api/QueryUnknownApiz");
            Assert.That(r.Status, Is.EqualTo(404), verb);
            Assert.That(Error(r), Is.EqualTo("API 'QueryUnknownApiz' does not exist. Did you mean 'QueryUnknownApis'? If it's new, restart the App."));
        }
        Assert.That((await send("HEAD", "/api/QueryUnknownApiz")).Status, Is.EqualTo(404));
        Assert.That(Error(await send("GET", "/api/SomethingElse")), Is.EqualTo("API 'SomethingElse' does not exist. If it's new, restart the App."));
        Assert.That(Error(await send("POST", "/api/QueryUnknownApiz[]")), Does.StartWith("API 'QueryUnknownApiz' does not exist"));
        Assert.That(Error(await send("GET", "/api/HiddenUnknownApiz")), Does.Not.Contain("HiddenUnknownApis"));
    });

    [Test]
    public Task Unknown_formats_return_404([Values("json", "csv", "nope")] string ext) => RunAsync(async send => {
        var r = await send("GET", "/api/QueryUnknownApiz." + ext);
        Assert.That(r.Status, Is.EqualTo(404), r.Body);
        Assert.That(Error(r), Does.StartWith("API 'QueryUnknownApiz' does not exist"));
        if (ext == "nope")
            Assert.That(Error(await send("GET", "/api/QueryUnknownApis.nope")), Is.EqualTo("API 'QueryUnknownApis' does not support the 'nope' format"));
    });

    [Test]
    public Task API_names_are_not_suggested_in_Production() => RunAsync(async send => {
        var r = await send("GET", "/api/QueryUnknownApiz");
        Assert.That(r.Status, Is.EqualTo(404));
        Assert.That(Error(r), Is.EqualTo("API 'QueryUnknownApiz' does not exist"));
    }, environment:"Production");

    [Test]
    public Task Existing_routes_are_unchanged([Values] bool disable) => RunAsync(async send => {
        Assert.That((await send("GET", "/api/QueryUnknownApis")).Body, Is.EqualTo("{\"result\":\"OK\"}"));
        Assert.That((await send("GET", "/api/queryunknownapis")).Status, Is.EqualTo(200));
        Assert.That((await send("GET", "/api/QueryUnknownApis.csv")).ContentType, Is.EqualTo("text/csv"));
        Assert.That((await send("GET", "/api")).ContentType, Is.EqualTo("application/json"));
        Assert.That((await send("GET", "/api/unknown-minimal")).Body, Is.EqualTo("minimal"));
        Assert.That((await send("GET", "/api/unknown-nested/1")).Body, Is.EqualTo("1"));
        Assert.That((await send("GET", "/api/unknown-controller")).Body, Is.EqualTo("controller"));
        Assert.That((await send("GET", "/api/other/path")).Body, Is.EqualTo("<html>"));
        Assert.That((await send("GET", "/page")).Body, Is.EqualTo("<html>"));
    }, disable:disable);

    [Test]
    public Task CatchAllHandlers_are_unchanged([Values] bool disable) => RunAsync(async send => {
        Assert.That((await send("GET", "/api/unknown-catchall")).Body, Is.EqualTo("catchall"));
        Assert.That((await send("GET", "/api/QueryUnknownApiz")).Status, Is.EqualTo(404));
    }, disable:disable, spaFallback:false);

    [Test]
    public Task Wrong_method_returns_405([Values] bool disable) => RunAsync(async send => {
        foreach (var verb in Verbs.Skip(1))
        {
            var r = await send(verb, "/api/QueryUnknownApis");
            Assert.That(r.Status, Is.EqualTo(405), verb);
            Assert.That(r.Allow, Is.EqualTo("GET"));
        }
    }, disable:disable, spaFallback:false);

    [Test]
    public Task Uses_App_fallback_when_disabled() => RunAsync(async send => {
        Assert.That((await send("GET", "/api/QueryUnknownApiz")).Body, Is.EqualTo("<html>"));
    }, disable:true);

    [Test]
    public Task Uses_ServiceStack_Routing_when_enabled() => RunAsync(async send => {
        Assert.That((await send("GET", "/api/QueryUnknownApis")).Status, Is.EqualTo(200));
        Assert.That((await send("GET", "/api/unknown-catchall")).Status, Is.Not.EqualTo(500));
        TestContext.Out.WriteLine(await send("GET", "/api/QueryUnknownApiz"));
    }, force:false);

    [Test]
    public Task OPTIONS_requests_are_unchanged([Values] bool disable) => RunAsync(async send => {
        Assert.That((await send("OPTIONS", "/api/QueryUnknownApiz")).ContentType, Is.Not.EqualTo("application/json"));
        TestContext.Out.WriteLine(await send("OPTIONS", "/api/QueryUnknownApis"));
    }, disable:disable);
}
