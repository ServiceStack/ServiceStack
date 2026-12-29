#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.Data;
using ServiceStack.DataAnnotations;
using ServiceStack.OrmLite;
using ServiceStack.Script;

namespace ServiceStack.Extensions.Tests;

public class DevRoom
{
    [AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Cost { get; set; }
}

public class QueryDevRooms : QueryDb<DevRoom>
{
    public decimal? CostGreaterThan { get; set; }
    public decimal? MinCots { get; set; }
    public int NotNullable { get; set; }
    [QueryDbField(Template = "{Field} >= {Value}", Field = "Cost")]
    public decimal? AtLeast { get; set; }
    public string? Known { get; set; }
}

public class DevRoomBooking
{
    [AutoIncrement]
    public int Id { get; set; }
    [References(typeof(DevRoom))]
    public int DevRoomId { get; set; }
    [DataMember(Name = "guest")]
    public string GuestName { get; set; } = "";
}

[NamedConnection("reports")]
public class DevReport
{
    public int Id { get; set; }
}

public class QueryDevReports : QueryDb<DevReport>
{
    public int[]? Ids { get; set; }
    public string? Titel { get; set; }
}

public interface IHasDevTenant
{
    string? Tenant { get; }
}

// Every property is a filter is used by something else, or can't be sent
[AutoPopulate(nameof(Populated), Value = "x")]
public class QueryDevRoomBookings : QueryDb<DevRoomBooking>, IJoin<DevRoomBooking, DevRoom>, IHasDevTenant
{
    public string? Tenant { get; set; }
    public int[]? Ids { get; set; }
    public string? Guest { get; set; }
    public string? GuestNameContains { get; set; }
    public decimal? DevRoomCost { get; set; }
    public string? DevRoomNameStartsWith { get; set; }
    public string? Populated { get; set; }
    [IgnoreDataMember]
    public string? Internal { get; set; }
}

public class QueryDevRoomsCustom : QueryDb<DevRoom>
{
    public string? Search { get; set; }
}

public class QueryDevRoomsFiltered : QueryDb<DevRoom>
{
    public string? Search { get; set; }
}

public class DevRoomServices : Service
{
    // Not a constructor argument, as other fixtures scan this assembly without registering AutoQuery
    private IAutoQueryDb AutoQuery => TryResolve<IAutoQueryDb>()!;

    public object Any(QueryDevRoomsCustom query)
    {
        using var db = AutoQuery.GetDb(query, Request);
        var q = AutoQuery.CreateQuery(query, Request!.GetRequestParams(), Request, db);
        if (query.Search != null)
            q.Where(x => x.Name.Contains(query.Search));
        return AutoQuery.Execute(query, q, Request, db);
    }
}

[NonParallelizable]
public class DevFeatureAutoQueryTests
{
    private const string BaseUrl = "http://localhost:20069";
    private string dbPath = "";
    private readonly HttpClient client = new() { BaseAddress = new Uri(BaseUrl) };
    private AutoQueryFeature autoQuery = null!;

    class AppHost() : AppHostBase(nameof(DevFeatureAutoQueryTests), typeof(DevRoomServices).Assembly);

    private async Task StartAsync(string environment = "Development", bool untyped = true)
    {
        dbPath = Path.Combine(Path.GetTempPath(), $"devautoquery-{Guid.NewGuid():N}.sqlite");
        var dbFactory = new OrmLiteConnectionFactory(dbPath, SqliteDialect.Provider);
        // Can't be connected to, which checking filters doesn't need
        dbFactory.RegisterConnection("reports", "Data Source=/missing/reports.db;Mode=ReadOnly", SqliteDialect.Provider);
        using (var db = dbFactory.OpenDbConnection())
        {
            db.DropAndCreateTable<DevRoom>();
            db.Insert(new DevRoom { Name = "single", Cost = 10 }, new DevRoom { Name = "suite", Cost = 100 });
        }

        var root = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
            ContentRootPath = root, WebRootPath = root, EnvironmentName = environment,
        });
        // The AppHost scans the whole assembly, which has services with dependencies this host doesn't register
        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = o.ValidateScopes = false);
        // Used by validators in other fixtures
        ServiceStackHost.InitOptions.ScriptContext.ScriptMethods.AddRange([new DbScriptsAsync(), new MyValidators()]);
        builder.Services.AddLogging(o => o.ClearProviders());
        builder.Services.AddSingleton<IDbConnectionFactory>(dbFactory);
        autoQuery = new AutoQueryFeature {
            EnableUntypedQueries = untyped,
            // Other fixtures change the attributes of their APIs before they're first used
            FilterAutoQueryRequestTypes = types => types.Where(x => x.Name.StartsWith("QueryDev")).ToList(),
        };
        autoQuery.IgnoreProperties.Add("Known");
        autoQuery.RegisterQueryFilter<QueryDevRoomsFiltered, DevRoom>((q, dto, _) => {
            if (dto.Search != null) q.Where(x => x.Name.Contains(dto.Search));
        });
        builder.Services.AddPlugin(autoQuery);
        builder.Services.AddServiceStack(typeof(DevRoomServices).Assembly);
        var app = builder.Build();
        app.UseDevFeature();
        app.UseServiceStack(new AppHost(), options => options.MapEndpoints());
        await app.StartAsync(BaseUrl);
    }

    [TearDown]
    public void TearDown()
    {
        AppHostBase.DisposeApp();
        try { File.Delete(dbPath); } catch (IOException) { /* still in use */ }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => client.Dispose();

    private async Task<int> CountAsync(string path)
    {
        var body = await client.GetStringAsync(path);
        return JsonSerializer.Deserialize<JsonElement>(body).GetProperty("results").GetArrayLength();
    }

    private async Task<string[]> WarningsAsync()
    {
        var status = JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync("/_dev/status"));
        Assert.That(status.GetProperty("ok").GetBoolean(), "ignored filters are warnings");
        return status.GetProperty("attention").EnumerateArray()
            .Where(x => x.GetProperty("source").GetString() == "request")
            .Select(x => x.GetProperty("message").GetString()!).ToArray();
    }

    [TestCase("minCots=50", "MinCots")]
    [TestCase("nmae=suite", "nmae")]
    public async Task Reports_filters_that_were_ignored(string query, string name)
    {
        await StartAsync();
        Assert.That(await CountAsync("/api/QueryDevRooms?" + query), Is.EqualTo(2), "unfiltered");
        await CountAsync("/api/QueryDevRooms?" + query);
        Assert.That(await WarningsAsync(), Is.EqualTo(new[] {
            $"GET /api/QueryDevRooms ignored '{name}': no matching field in DevRoom or AutoQuery convention" }));
    }

    [TestCase("/api/QueryDevRooms", 2)]
    [TestCase("/api/QueryDevRooms?costGreaterThan=50", 1)]
    [TestCase("/api/QueryDevRooms?atLeast=50", 1)]
    [TestCase("/api/QueryDevRooms?Cost>=50", 1)]
    [TestCase("/api/QueryDevRooms?nameStartsWith=su", 1)]
    [TestCase("/api/QueryDevRooms?ids=1,2", 2)]
    [TestCase("/api/QueryDevRooms?skip=1&take=1&orderBy=Name&include=total&fields=id,name&jsconfig=edv", 1)]
    [TestCase("/api/QueryDevRooms?known=1", 2)]
    [TestCase("/api/QueryDevRoomsCustom?search=su", 1)]
    [TestCase("/api/QueryDevRoomsFiltered?search=su", 1)]
    public async Task Does_not_report_filters_that_are_used(string path, int count)
    {
        await StartAsync();
        Assert.That(await CountAsync(path), Is.EqualTo(count));
        Assert.That(await WarningsAsync(), Is.Empty);
    }

    [Test]
    public async Task Reports_untyped_filters_when_they_are_disabled()
    {
        await StartAsync(untyped: false);
        Assert.That(await CountAsync("/api/QueryDevRooms?name=suite"), Is.EqualTo(2));
        Assert.That((await WarningsAsync()).Single(), Does.Contain("'name'").And.Contain("EnableUntypedQueries"));
    }

    [Test]
    public async Task Check_reports_properties_that_never_filter()
    {
        await StartAsync();
        var result = AppCheck.Run(HostContext.AssertAppHost());
        var warnings = result.Attention.Where(x => x.Source == "autoquery").ToList();

        Assert.That(result.Checked, Does.Contain("autoquery"));
        Assert.That(warnings.Select(x => x.Severity).Distinct(), Is.EqualTo(new[] { DevAttention.Warning }));
        // Unlike /_dev/status, includes properties that a request hasn't used
        Assert.That(warnings.Select(x => x.Message.LeftPart(' ')), Is.EqualTo(new[] {
            "QueryDevReports.Titel", "QueryDevRooms.MinCots", "QueryDevRooms.NotNullable",
        }));
        Assert.That(warnings.First(x => x.Message.StartsWith("QueryDevRooms.")).Message, Is.EqualTo(
            "QueryDevRooms.MinCots doesn't filter its results, there's no matching field in DevRoom or AutoQuery convention"));
        Assert.That(warnings.First().Hint, Does.Contain("IgnoreProperties"));
    }

    [Test]
    public async Task Check_continues_when_an_API_could_not_be_checked()
    {
        await StartAsync();
        OrmLiteConnectionFactory.NamedConnections.Remove("reports");
        var result = AppCheck.Run(HostContext.AssertAppHost());
        var warnings = result.Attention.Where(x => x.Source == "autoquery").Select(x => x.Message).ToList();

        Assert.That(warnings, Has.Count.EqualTo(3));
        Assert.That(warnings[0], Does.StartWith("Could not check the filters of QueryDevReports: ").And.Contain("'reports'"));
        Assert.That(warnings[1], Does.StartWith("QueryDevRooms.MinCots "));
    }

    [Test]
    public async Task Collects_nothing_outside_Development()
    {
        await StartAsync("Production");
        Assert.That(DevFeature.Current, Is.Null);
        Assert.That(await CountAsync("/api/QueryDevRooms?minCots=50"), Is.EqualTo(2));
    }
}
