#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.DataAnnotations;
using ServiceStack.OrmLite;

namespace ServiceStack.Extensions.Tests;

public class DevFeatureFails : IGet, IReturn<EmptyResponse>
{
    public bool NotFound { get; set; }
}

public class DevFeatureOrder : IPost, IReturn<DevFeatureOrder>
{
    public string? Name { get; set; }
    public int Qty { get; set; }
    public DevFeatureContract? Contract { get; set; }
    public DevFeatureItem? Item { get; set; }
    public List<DevFeatureItem>? Items { get; set; }
    public Dictionary<string, DevFeatureItem>? Map { get; set; }
    public Dictionary<string, string>? Meta { get; set; }
    public object? Any { get; set; }
}
[DataContract]
public class DevFeatureContract
{
    [DataMember(Name = "alias")]
    public string? Renamed { get; set; }
}
public class DevFeatureItem
{
    public string? Sku { get; set; }
}

public class DevFeatureSql : IPost, IReturn<EmptyResponse>
{
    public string? Name { get; set; }
    public string? UserPassword { get; set; }
    [Input(Type = "password")]
    public string? Pin { get; set; }
    public string? Wrap { get; set; }
    public DevFeatureSecrets? Nested { get; set; }
    public List<string>? Tags { get; set; }
}
public class DevFeatureSecrets
{
    public string? Api_Key { get; set; }
    public string? Label { get; set; }
}
public class DevFeatureHidden : IPost, IReturn<EmptyResponse>
{
    public string? Anything { get; set; }
}
public class DevFeatureInvalid : IPost, IReturn<EmptyResponse>
{
    public string? Email { get; set; }
}
public class DevFeatureTable
{
    [AutoIncrement]
    public int Id { get; set; }
    [Required]
    public string? Name { get; set; }
    public string? Password { get; set; }
    public string? Hash { get; set; }
    public string? Pin { get; set; }
    public int Qty { get; set; }
}

public class DevFeatureServices : Service
{
    // Fails as DevFeatureTable.Name is required, or as it does not have a table
    public async Task<object> Post(DevFeatureSql request)
    {
        using var db = new OrmLiteConnectionFactory(":memory:", SqliteDialect.Provider).OpenDbConnection();
        db.CreateTable<DevFeatureTable>();
        await db.InsertAsync(new DevFeatureTable { Name = "first" });
        try
        {
            if (request.Name != null)
                await db.SelectAsync<DevFeatureItem>("Sku LIKE @a OR Sku = @b OR Sku = @c",
                    new { a = $"%{request.Name}%", b = request.UserPassword, c = "generated-token" });
            else
                await db.InsertAsync(new DevFeatureTable {
                    Password = request.UserPassword, Hash = "generated-hash", Pin = request.Pin, Qty = 7 });
        }
        catch (Exception e) when (request.Wrap != null)
        {
            throw new Exception(request.Wrap, e);
        }
        return new EmptyResponse();
    }

    public object Post(DevFeatureHidden request) => throw new Exception("hidden boom");

    public object Post(DevFeatureInvalid request) =>
        throw new ArgumentException("is not an email", nameof(request.Email));

    public object Post(DevFeatureOrder request) => request;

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

    private async Task StartAsync(string environment, bool debugMode = true, Action<DevFeature>? configure = null, bool enable = true,
        IPlugin? plugin = null)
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
        if (plugin != null)
            builder.Services.AddPlugin(plugin);
        builder.Services.AddServiceStack(typeof(DevFeatureTests).Assembly);

        var app = builder.Build();
        if (enable)
            app.UseDevFeature(configure);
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
        if (ServiceStackHost.Instance == null) // the test was ignored
            return;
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
        Assert.That(status.GetProperty("startedAt").GetDateTime(), Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(1)));
        Assert.That(status.EnumerateObject().Select(x => x.Name), Is.SubsetOf(
            new[] { "ok", "ready", "startedAt", "hotReloadedAt", "contentRoot", "attention" }), "only what an Agent would act on");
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
        Assert.That(error.TryGetProperty("lastSeen", out _));
    }

    private async Task<List<JsonElement>> RequestsAsync(string query = "") =>
        (await GetJsonAsync("/_dev/requests" + query)).GetProperty("requests").EnumerateArray().ToList();

    private static string? Str(JsonElement el, string name) => el.TryGetProperty(name, out var value) ? value.ToString() : null;

    [Test]
    public async Task Failed_requests_have_their_input_and_failed_SQL()
    {
        await StartAsync("Development");
        await PostAsync("""{"userPassword":"p@ss-input","pin":"98765","tags":["x"]}""", "/api/DevFeatureSql");
        await PostAsync("""{"userPassword":"p@ss-input","pin":"98765","tags":["y"]}""", "/api/DevFeatureSql");

        var details = Str(Attention(await GetJsonAsync("/_dev/status"), "request").Single(), "details")!;
        Assert.That(details, Does.StartWith("/_dev/requests?id="));
        var request = (await RequestsAsync(details.Substring("/_dev/requests".Length))).Single();
        Assert.That(Str(request, "request"), Is.EqualTo("POST /api/DevFeatureSql"));
        Assert.That(Str(request, "requestType"), Is.EqualTo(nameof(DevFeatureSql)));
        Assert.That(Str(request, "count"), Is.EqualTo("2"));
        Assert.That(Str(request, "error"), Does.Contain("NOT NULL constraint failed: DevFeatureTable.Name"));
        Assert.That(Str(request, "at"), Does.Contain("DevFeatureTests.cs:"));

        var input = request.GetProperty("input");
        Assert.That(Str(input, "tags"), Is.EqualTo("[\"y\"]"), "the latest input");
        Assert.That(Str(input, "userPassword"), Is.EqualTo("(hidden)"));
        Assert.That(Str(input, "pin"), Is.EqualTo("(hidden)"));

        Assert.That(Str(request, "sql"), Does.StartWith("INSERT INTO"));
        var sqlParams = request.GetProperty("sqlParams");
        Assert.That(sqlParams.GetProperty("@Name").ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(sqlParams.GetProperty("@Qty").GetInt32(), Is.EqualTo(7));
        Assert.That(Str(sqlParams, "@Password"), Is.EqualTo("(hidden)"));
        Assert.That(Str(sqlParams, "@Pin"), Is.EqualTo("(hidden)"));
        Assert.That(Str(sqlParams, "@Hash"), Is.EqualTo("(string, 14 chars)"));

        await GetJsonAsync("/_dev/requests?id=999", 404);
    }

    [Test]
    public async Task Finds_SQL_of_wrapped_exceptions_and_shows_values_from_the_input()
    {
        await StartAsync("Development");
        await PostAsync("""{"name":"needle","userPassword":"p@ss-input","wrap":"bad p@ss-input"}""", "/api/DevFeatureSql?api_key=key-query&ss-id=session-query&other=shown");

        var request = (await RequestsAsync()).Single();
        Assert.That(Str(request, "sql"), Does.Contain("LIKE"));
        Assert.That(request.GetProperty("sqlParams").EnumerateObject().Select(x => x.Value.ToString()),
            Is.EquivalentTo(new[] { "%needle%", "(hidden)", "(string, 15 chars)" }));
        Assert.That(Str(request, "error"), Is.EqualTo("Exception: bad (hidden)"));
        Assert.That(Str(request.GetProperty("input"), "other"), Is.EqualTo("shown"));
    }

    [Test]
    public async Task Never_shows_secrets()
    {
        await StartAsync("Development", plugin: new RequestLogsFeature {
            HideRequestBodyForRequestDtoTypes = [typeof(DevFeatureHidden)],
        });
        client.DefaultRequestHeaders.Add("Authorization", "Bearer secret-bearer");
        client.DefaultRequestHeaders.Add("Cookie", "ss-id=secret-cookie");
        try
        {
            await PostAsync("""{"userPassword":"secret-password","pin":"secret-pin","wrap":"has secret-password","nested":{"api_Key":"secret-key","label":"visible"}}""", "/api/DevFeatureSql?token=secret-query&ss-id=secret-session");
            await PostAsync("""{"anything":"secret-hidden"}""", "/api/DevFeatureHidden?other=secret-other");
        }
        finally
        {
            client.DefaultRequestHeaders.Clear();
        }
        var hidden = (await RequestsAsync()).Single(x => Str(x, "requestType") == nameof(DevFeatureHidden));
        Assert.That(Str(hidden, "input"), Is.EqualTo("(hidden)"));
        var json = await client.GetStringAsync("/_dev/requests") + await client.GetStringAsync("/_dev/status");
        Assert.That(json, Does.Contain("visible").And.Contain("DevFeatureSql"));
        Assert.That(json, Does.Not.Contain("secret-").And.Not.Contain("generated-"));
    }

    [Test]
    public async Task Expected_errors_are_only_in_requests_and_never_replace_unexpected_ones()
    {
        await StartAsync("Development", configure: feature => feature.MaxRequests = 4);
        await PostAsync("""{"email":"nope"}""", "/api/DevFeatureInvalid");
        var invalid = (await RequestsAsync()).Single();
        Assert.That(Str(invalid, "status"), Is.EqualTo("400"));
        Assert.That(Str(invalid.GetProperty("input"), "email"), Is.EqualTo("nope"));
        Assert.That(invalid.TryGetProperty("sql", out _), Is.False);
        var status = await GetJsonAsync("/_dev/status");
        Assert.That(status.GetProperty("ok").GetBoolean());
        Assert.That(Attention(status, "request"), Is.Empty);

        await client.GetAsync("/api/DevFeatureFails");
        await PostAsync("{}", "/api/DevFeatureSql");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i =>
            client.GetAsync($"/DevFeatureFails/{i}").ContinueWith(_ => client.GetAsync("/api/DevFeatureFails?NotFound=true")).Unwrap()));
        await PostAsync("""{"email":"nope"}""", "/api/DevFeatureInvalid");

        var requests = await RequestsAsync();
        Assert.That(requests.Count, Is.LessThanOrEqualTo(4));
        Assert.That(requests.Count(x => x.GetProperty("status").GetInt32() >= 500), Is.EqualTo(2));
    }

    [Test]
    public async Task Successful_requests_are_not_kept_and_large_input_is_cut()
    {
        await StartAsync("Development");
        await PostAsync("""{"name":"a"}""");
        Assert.That(await RequestsAsync(), Is.Empty);

        var tags = string.Join(",", Enumerable.Range(0, 50).Select(x => $"\"tag{x}\""));
        await PostAsync($"{{\"tags\":[{tags}],\"nested\":{{\"label\":\"{new string('x', 5000)}\"}}}}", "/api/DevFeatureSql");
        var input = (await RequestsAsync()).Single().GetProperty("input");
        Assert.That(input.GetProperty("tags").GetArrayLength(), Is.EqualTo(11));
        Assert.That(Str(input.GetProperty("nested"), "label"), Has.Length.LessThan(250).And.EndsWith("(5000 chars)"));
    }

    private async Task<(int Status, string Body)> PostAsync(string json, string path = "/api/DevFeatureOrder")
    {
        using var res = await client.PostAsync(path, new StringContent(json, Encoding.UTF8, "application/json"));
        return ((int)res.StatusCode, await res.Content.ReadAsStringAsync());
    }

    private async Task<string[]> IgnoredAsync() => Attention(await GetJsonAsync("/_dev/status"), "request")
        .Select(x => x.GetProperty("message").GetString()!.RightPart(' ').RightPart(' ')).Order().ToArray();

    [Test]
    public async Task Reports_unknown_JSON_properties_without_changing_the_response()
    {
        if (!useEndpoints) Assert.Ignore("Only for System.Text.Json, used by MapEndpoints()");
        const string json = """
            {"name":"a","quantity":2,"item":{"skew":"x"},"items":[{"sku":"1"},{"cost":1},{"cost":2}],"map":{"k":{"size":1}},"contract":{"renamed":"x"},"meta":{"x":"y"},"any":{"z":1}}
            """;
        await StartAsync("Development");
        var response = await PostAsync(json);
        Assert.That(await IgnoredAsync(), Is.EqualTo(new[] {
            "ignored 'contract.renamed': not a property of DevFeatureContract",
            "ignored 'item.skew': not a property of DevFeatureItem",
            "ignored 'items[].cost': not a property of DevFeatureItem",
            "ignored 'map.k.size': not a property of DevFeatureItem",
            "ignored 'quantity': not a property of DevFeatureOrder",
        }));

        AppHostBase.DisposeApp();
        await StartAsync("Development", enable: false);
        Assert.That(response, Is.EqualTo(await PostAsync(json)));
        Assert.That(response.Status, Is.EqualTo(200));
        Assert.That(response.Body, Does.Contain("\"qty\":0").And.Contain("\"contract\":{}"), "reported properties were not bound");
    }

    [TestCase("""{"NAME":"a","qty":1,"contract":{"alias":"b"},"item":null,"items":[],"meta":{"any":"thing"},"any":{"x":[{"y":1}]}}""")]
    [TestCase("{}")]
    [TestCase("\uFEFF{\"name\":\"a\"}")]
    [TestCase("""{"name":"a","jsconfig":"edv"}""")]
    public async Task Does_not_report_known_JSON_properties(string json)
    {
        if (!useEndpoints) Assert.Ignore("Only for System.Text.Json, used by MapEndpoints()");
        await StartAsync("Development");
        Assert.That((await PostAsync(json)).Status, Is.EqualTo(200));
        Assert.That(await IgnoredAsync(), Is.Empty);
    }

    [TestCase("""{"qty":"abc"}""")]
    [TestCase("{not json")]
    public async Task Invalid_JSON_still_fails_with_the_same_response(string json)
    {
        if (!useEndpoints) Assert.Ignore("Only for System.Text.Json, used by MapEndpoints()");
        await StartAsync("Development");
        var response = await PostAsync(json);
        AppHostBase.DisposeApp();
        await StartAsync("Development", enable: false);
        Assert.That(response.Status, Is.EqualTo(400), response.Body);
        Assert.That(WithoutStackTrace(response.Body), Is.EqualTo(WithoutStackTrace((await PostAsync(json)).Body)));
    }

    private static string WithoutStackTrace(string body) =>
        System.Text.RegularExpressions.Regex.Replace(body, "\"stackTrace\":\"([^\"\\\\]|\\\\.)*\"", "");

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
        await StartAsync("Development");
        var migrator = new Migrator(dbFactory, typeof(DevMigration1000), typeof(DevMigration1001));
        var checks = ServiceStackHost.Instance.Checks;
        checks["migrations"] = () => migrator.GetPendingMigrations()
            .Select(x => new DevAttention(DevAttention.Warning, null, $"{x.Name} has not been run"));
        checks["broken"] = () => throw new Exception("check failed");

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

    [Test]
    public async Task Is_not_enabled_by_default()
    {
        await StartAsync("Development", enable: false);
        Assert.That(DevFeature.Current, Is.Null);
        Assert.That(await client.GetStringAsyncOrBody("/_dev/status"), Is.EqualTo("<html>node</html>"));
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
