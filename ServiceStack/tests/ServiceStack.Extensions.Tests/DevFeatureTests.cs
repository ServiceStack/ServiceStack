#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.OrmLite;

namespace ServiceStack.Extensions.Tests;

public class DevFeatureFails : IGet, IReturn<EmptyResponse>
{
    public bool NotFound { get; set; }
}

public class DevFeatureServices : Service
{
    public object Get(DevFeatureFails request) => request.NotFound
        ? throw HttpError.NotFound("expected")
        : throw new InvalidOperationException("dev boom");
}


[TestFixture(true)]
[TestFixture(false)]
[NonParallelizable]
public class DevFeatureTests(bool useEndpoints)
{
    private const string BaseUrl = "http://localhost:20049";
    private readonly string dbPath = Path.Combine(Path.GetTempPath(), $"devfeature-{Guid.NewGuid():N}.sqlite");
    private readonly HttpClient client = new() { BaseAddress = new Uri(BaseUrl) };
    private StartupTasks? holdTasks;

    public class DevMigration1000 : MigrationBase {}
    public class DevMigration1001 : MigrationBase {}

    class AppHost() : AppHostBase(nameof(DevFeatureTests), typeof(DevFeatureTests).Assembly);

    private async Task StartAsync(string environment, bool debugMode = true, Action<DevFeature>? configure = null)
    {
        holdTasks = StartupTasks.Instance;
        StartupTasks.Instance = new StartupTasks();
        var root = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
            ContentRootPath = root, WebRootPath = root, EnvironmentName = environment,
        });
        // The AppHost scans the whole assembly, which has services with dependencies this host doesn't register
        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = o.ValidateScopes = false);
        builder.Services.AddLogging(o => o.ClearProviders());
        var feature = new DevFeature();
        configure?.Invoke(feature);
        builder.Services.AddPlugin(feature);
        builder.Services.AddServiceStack(typeof(DevFeatureTests).Assembly);

        var app = builder.Build();
        // What the templates' MapNotFoundToNode() does
        app.Use(async (ctx, next) => {
            await next();
            if (ctx.Response.StatusCode == 404 && !ctx.Response.HasStarted)
                await ctx.Response.WriteAsync("<html>node</html>");
        });
        var appHost = new AppHost();
        app.UseServiceStack(appHost, options => {
            if (useEndpoints) options.MapEndpoints();
        });
        appHost.Config.DebugMode = debugMode;
        await app.StartAsync(BaseUrl);
    }

    [TearDown]
    public void TearDown()
    {
        AppHostBase.DisposeApp();
        StartupTasks.Instance = holdTasks!;
        try { File.Delete(dbPath); } catch (IOException) { /* still in use */ }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => client.Dispose();

    private async Task<JsonElement> GetJsonAsync(string path, int status = 200)
    {
        using var res = await client.GetAsync(path);
        var body = await res.Content.ReadAsStringAsync();
        Assert.That((int)res.StatusCode, Is.EqualTo(status), body);
        Assert.That(res.Content.Headers.ContentType!.MediaType, Is.EqualTo("application/json"), body);
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static List<JsonElement> Attention(JsonElement status, string source) =>
        status.GetProperty("attention").EnumerateArray().Where(x => x.GetProperty("source").GetString() == source).ToList();

    [Test]
    public async Task Lists_endpoints_and_returns_JSON_for_unknown_paths()
    {
        await StartAsync("Development");
        foreach (var path in new[] { "/_dev", "/_dev/" })
            Assert.That((await GetJsonAsync(path)).GetProperty("endpoints").TryGetProperty("/_dev/status", out _));
        var notFound = await GetJsonAsync("/_dev/unknown/path", 404);
        Assert.That(notFound.GetProperty("endpoints").TryGetProperty("/_dev/status", out _));
    }

    [Test]
    public async Task Status_describes_running_app()
    {
        await StartAsync("Development");
        var status = await GetJsonAsync("/_dev/status");
        Assert.That(status.GetProperty("ready").GetBoolean());
        var app = status.GetProperty("app");
        Assert.That(app.GetProperty("processId").GetInt32(), Is.EqualTo(Environment.ProcessId));
        var assembly = app.GetProperty("assemblies").EnumerateArray()
            .First(x => x.GetProperty("name").GetString() == "ServiceStack.Extensions.Tests");
        Assert.That(assembly.GetProperty("buildId").GetGuid(),
            Is.EqualTo(typeof(DevFeatureTests).Module.ModuleVersionId));
        Assert.That(Attention(status, "build"), Is.Empty);
    }

    [Test]
    public async Task Reports_only_unexpected_request_errors_with_their_source()
    {
        await StartAsync("Development");
        await client.GetAsync("/api/DevFeatureFails?NotFound=true");
        await client.GetAsync("/api/DevFeatureFails");
        await client.GetAsync("/api/DevFeatureFails");

        var status = await GetJsonAsync("/_dev/status");
        Assert.That(status.GetProperty("ok").GetBoolean(), Is.False);
        var error = Attention(status, "request").Single();
        Assert.That(error.GetProperty("message").GetString(), Does.Contain("DevFeatureFails").And.Contain("dev boom"));
        Assert.That(error.GetProperty("at").GetString(), Does.Contain("DevFeatureTests.cs:"));
        Assert.That(error.GetProperty("count").GetInt32(), Is.EqualTo(2));
    }

    [Test]
    public async Task Reports_startup_failures()
    {
        await StartAsync("Development", configure: _ => {
            StartupTasks.Register("bad-task", () => throw new Exception("task failed"));
        });
        // Startup exceptions are only recorded when DebugMode is off, otherwise they stop the App from starting
        ServiceStackHost.Instance.StartUpErrors.Add(new ResponseStatus("Exception", "broken plugin"));

        var status = await GetJsonAsync("/_dev/status");
        Assert.That(status.GetProperty("ok").GetBoolean(), Is.False);
        Assert.That(Attention(status, "startupTask").Single().GetProperty("message").GetString(),
            Does.Contain("bad-task").And.Contain("task failed"));
        Assert.That(Attention(status, "startup").Any(x => x.GetProperty("message").GetString()!.Contains("broken plugin")));
    }

    [Test]
    public async Task Runs_checks_including_pending_migrations()
    {
        var dbFactory = new OrmLiteConnectionFactory(dbPath, SqliteDialect.Provider);
        await StartAsync("Development", configure: feature => {
            var migrator = new Migrator(dbFactory, typeof(DevMigration1000), typeof(DevMigration1001));
            feature.Checks["migrations"] = () => migrator.GetPendingMigrations()
                .Select(x => new DevAttention(DevAttention.Warning, null, $"{x.Name} has not been run"));
            feature.Checks["broken"] = () => throw new Exception("check failed");
        });

        async Task<string[]> pending() => Attention(await GetJsonAsync("/_dev/status"), "migrations")
            .Select(x => x.GetProperty("message").GetString()!.LeftPart(' ')).ToArray();

        Assert.That(await pending(), Is.EqualTo(new[] { nameof(DevMigration1000), nameof(DevMigration1001) }));
        using (var db = dbFactory.OpenDbConnection())
            Assert.That(db.TableExists<Migration>(), Is.False, "should not change the database");

        new Migrator(dbFactory, typeof(DevMigration1000)).Run();
        Assert.That(await pending(), Is.EqualTo(new[] { nameof(DevMigration1001) }));
        new Migrator(dbFactory, typeof(DevMigration1000), typeof(DevMigration1001)).Run();
        var status = await GetJsonAsync("/_dev/status");
        Assert.That(Attention(status, "migrations"), Is.Empty);
        Assert.That(Attention(status, "broken").Single().GetProperty("message").GetString(), Does.Contain("check failed"));
    }

    [Test]
    public async Task Rejects_non_local_hosts()
    {
        await StartAsync("Development");
        using var req = new HttpRequestMessage(HttpMethod.Get, "/_dev/status") { Headers = { Host = "evil.example.org" } };
        using var res = await client.SendAsync(req);
        Assert.That(res.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task Is_not_an_API()
    {
        await StartAsync("Development");
        Assert.That(await client.GetStringAsync("/types/metadata.json"), Does.Not.Contain("_dev"));
    }

    [TestCase("Production")]
    [TestCase("Staging")]
    public async Task Is_not_registered_outside_Development_even_in_DebugMode(string environment)
    {
        await StartAsync(environment, debugMode: true);
        Assert.That(HostContext.DebugMode);
        Assert.That(ServiceStackHost.Instance.ServiceExceptionHandlers, Is.Empty);
        foreach (var path in new[] { "/_dev", "/_dev/status" })
            Assert.That(await client.GetStringAsyncOrBody(path), Is.EqualTo("<html>node</html>"));
    }
}

static class DevFeatureTestExtensions
{
    public static async Task<string> GetStringAsyncOrBody(this HttpClient client, string path)
    {
        using var res = await client.GetAsync(path);
        return await res.Content.ReadAsStringAsync();
    }
}
