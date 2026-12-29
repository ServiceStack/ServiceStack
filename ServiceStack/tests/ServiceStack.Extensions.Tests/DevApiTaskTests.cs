#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.Auth;
using ServiceStack.Data;
using ServiceStack.OrmLite;
using ServiceStack.Script;

namespace ServiceStack.Extensions.Tests;

public class DevApiAnon : IGet, IReturn<DevApiResponse>
{
    public string? Name { get; set; }
}
[ValidateIsAuthenticated]
public class DevApiAuth : IGet, IReturn<DevApiResponse> {}
[ValidateHasRole("Manager")]
public class DevApiManager : IPost, IReturn<DevApiResponse>
{
    [ValidateNotEmpty]
    public string? Name { get; set; }
    public int Count { get; set; }
}
[Authorize(Roles = "Manager")]
public class DevApiAuthorize : IGet, IReturn<DevApiResponse> {}
public class DevApiItem
{
    public int Id { get; set; }
    public string? Name { get; set; }
}
public class QueryDevApiItems : QueryDb<DevApiItem>
{
    public string? NameContains { get; set; }
}
public class DevApiFails : IGet, IReturn<DevApiResponse> {}

public class DevApiResponse
{
    public string? Result { get; set; }
    public string? UserName { get; set; }
}

public class DevApiServices : Service
{
    private async Task<DevApiResponse> RespondAsync(string? result = null) =>
        new() { Result = result, UserName = (await GetSessionAsync()).UserAuthName };

    public Task<DevApiResponse> Any(DevApiAnon request) => RespondAsync(request.Name);
    public Task<DevApiResponse> Any(DevApiAuth request) => RespondAsync();
    public Task<DevApiResponse> Any(DevApiManager request) => RespondAsync($"{request.Name}:{request.Count}");
    public Task<DevApiResponse> Any(DevApiAuthorize request) => RespondAsync();
    public object Any(DevApiFails request) => Db.SqlScalar<int>("SELECT Missing FROM NoTable");
}

/// <summary>
/// --AppTasks=api:Name, which calls APIs without starting the server
/// </summary>
[NonParallelizable]
public class DevApiTaskTests
{
    private const string Employee = "employee@email.com";
    private const string Manager = "manager@email.com";

    class AppHost() : AppHostBase(nameof(DevApiTaskTests), typeof(DevApiServices).Assembly)
    {
        public override void Configure() => IdentityJwtAuthProviderTests.CreateIdentityUsers(ApplicationServices);
    }

    private string dbPath = "";
    private DevFeature feature = null!;

    private void Init(string environment = "Development", bool endpoints = true)
    {
        var root = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
            ContentRootPath = root, WebRootPath = root, EnvironmentName = environment,
        });
        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = o.ValidateScopes = false);
        var services = builder.Services;
        services.AddLogging(o => o.ClearProviders());
        services.AddAuthentication(options => {
                options.DefaultScheme = IdentityConstants.ApplicationScheme;
                options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
            })
            .AddIdentityCookies();
        services.AddAuthorization();
        dbPath = Path.Combine(Path.GetTempPath(), $"devapi-{Guid.NewGuid():N}.sqlite");
        services.AddSingleton<IDbConnectionFactory>(new OrmLiteConnectionFactory($"DataSource={dbPath};Cache=Shared", SqliteDialect.Provider));
        services.AddDbContext<ApplicationDbContext>();
        services.AddIdentityCore<ApplicationUser>()
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();
        ServiceStackHost.InitOptions.ScriptContext.ScriptMethods.AddRange([new DbScriptsAsync(), new MyValidators()]);
        services.AddPlugin(new AuthFeature(IdentityAuth.For<ApplicationUser>(options => {
            options.SessionFactory = () => new CustomUserSession();
            options.CredentialsAuth();
        })));
        services.AddPlugin(new AutoQueryFeature());
        services.AddServiceStack(typeof(DevApiServices).Assembly);

        // The server is never started
        var app = builder.Build();
        app.UseDevFeature(x => feature = x);
        app.UseServiceStack(new AppHost(), options => {
            if (endpoints) options.MapEndpoints();
        });
    }

    [TearDown]
    public void TearDown()
    {
        AppHostBase.DisposeApp();
        try { File.Delete(dbPath); } catch (IOException) { /* still in use */ }
    }

    private async Task<(int Status, string Body)> CallAsync(string api, string? user = null, string? body = null)
    {
        var result = await feature.CallApiAsync(api, user, () => body);
        return (result.Status, Encoding.UTF8.GetString(result.Body));
    }

    [Test]
    public async Task Calls_APIs_with_the_access_rules_of_each_user()
    {
        Init();
        var statuses = new Dictionary<string, int[]>();
        foreach (var api in new[] { nameof(DevApiAnon), nameof(DevApiAuth), nameof(DevApiManager), nameof(DevApiAuthorize) })
        {
            statuses[api] = [
                (await CallAsync(api, body: """{"name":"A"}""")).Status,
                (await CallAsync(api, Employee, """{"name":"A"}""")).Status,
                (await CallAsync(api, Manager, """{"name":"A"}""")).Status,
            ];
        }
        Assert.That(statuses[nameof(DevApiAnon)], Is.EqualTo(new[] { 200, 200, 200 }));
        Assert.That(statuses[nameof(DevApiAuth)], Is.EqualTo(new[] { 401, 200, 200 }));
        Assert.That(statuses[nameof(DevApiManager)], Is.EqualTo(new[] { 401, 403, 200 }));
        Assert.That(statuses[nameof(DevApiAuthorize)], Is.EqualTo(new[] { 401, 403, 200 }));
    }

    [Test]
    public async Task Is_only_signed_in_as_the_user_of_each_call()
    {
        Init();
        Assert.That((await CallAsync(nameof(DevApiAuth), Manager)).Body, Does.Contain(Manager));
        Assert.That((await CallAsync(nameof(DevApiAuth), Employee)).Body, Does.Contain(Employee));
        Assert.That((await CallAsync(nameof(DevApiAuth))).Status, Is.EqualTo(401));
        var ex = Assert.ThrowsAsync<InfoException>(() => CallAsync(nameof(DevApiAuth), "nobody@email.com"));
        Assert.That(ex!.Message, Does.Contain("nobody@email.com"));
    }

    [Test]
    public async Task Sends_the_query_string_and_body()
    {
        Init();
        Assert.That((await CallAsync("DevApiAnon?Name=A,B%3BC")).Body, Does.Contain("A,B;C"));
        Assert.That((await CallAsync("devapianon?name=x")).Status, Is.EqualTo(200));
        Assert.That((await CallAsync(nameof(DevApiManager), Manager, """{"name":"A","count":2}""")).Body, Does.Contain("A:2"));
        Assert.That((await CallAsync("DevApiManager?Name=Q&Count=3", Manager)).Body, Does.Contain("Q:3"));
        var invalid = await CallAsync(nameof(DevApiManager), Manager, """{"count":2}""");
        Assert.That(invalid.Status, Is.EqualTo(400));
        Assert.That(invalid.Body, Does.Contain("Name"));
    }

    [Test]
    public async Task Reports_unknown_APIs_and_failures()
    {
        Init();
        var unknown = await CallAsync("DevApiAnom");
        Assert.That(unknown.Status, Is.EqualTo(404));
        Assert.That(unknown.Body, Does.Contain("DevApiAnon"));

        var failed = await feature.CallApiAsync(nameof(DevApiFails));
        Assert.That(failed.Status, Is.EqualTo(500));
        Assert.That(failed.Failure!.Sql, Does.Contain("NoTable"));
        var text = failed.ToText();
        Assert.That(text, Does.StartWith("GET /api/DevApiFails (not signed in)\n500 Internal Server Error\n"));
        Assert.That(text, Does.Contain("Failed request:").And.Contain("NoTable"));
    }

    [Test]
    public async Task Reports_names_that_were_ignored()
    {
        Init();
        async Task<string[]> Ignored(string api, string? body = null)
        {
            var result = await feature.CallApiAsync(api, Manager, () => body);
            foreach (var warning in result.Warnings)
                Assert.That(result.ToText(), Does.Contain("WARN  " + warning.Message));
            return result.Warnings.Select(x => x.Message.RightPart(" ignored '").LeftPart("'")).ToArray();
        }

        Assert.That(await Ignored("DevApiAnon?Nam=A&name=B&jsconfig=eccn"), Is.EqualTo(new[] { "Nam" }));
        Assert.That(await Ignored("DevApiAnon?Name=A"), Is.Empty);
        Assert.That(await Ignored("DevApiManager?Coun=1", """{"name":"A","cuont":2}"""), Is.EquivalentTo(new[] { "Coun", "cuont" }));
        Assert.That(await Ignored(nameof(DevApiManager), """{"name":"A","count":2}"""), Is.Empty);

        using (var db = HostContext.AppHost.GetDbConnection())
            db.CreateTableIfNotExists<DevApiItem>();
        Assert.That(await Ignored("QueryDevApiItems?NameContains=A&IdGreaterThan=1&Take=1&OrderBy=Name"), Is.Empty);
        Assert.That(await Ignored("QueryDevApiItems?NameContain=A"), Is.EqualTo(new[] { "NameContain" }));
    }

    [Test]
    public void Is_not_available_outside_of_Development()
    {
        Init("Production");
        var ex = Assert.ThrowsAsync<InfoException>(() => CallAsync(nameof(DevApiAnon)));
        Assert.That(ex!.Message, Does.Contain("only available in Development"));
    }

    [Test]
    public void Requires_Endpoint_Routing()
    {
        Init(endpoints: false);
        Assert.That(Assert.ThrowsAsync<InfoException>(() => CallAsync(nameof(DevApiAnon)))!.Message, Does.Contain("MapEndpoints"));
    }
}
