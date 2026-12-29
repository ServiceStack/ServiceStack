#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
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
using ServiceStack.OrmLite.Sqlite;
using ServiceStack.Script;

namespace ServiceStack.Extensions.Tests;

public class UtcLoan
{
    [AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public DateTime LoanDate { get; set; }
    public DateTime? ReturnedDate { get; set; }
}
public class QueryUtcLoans : QueryDb<UtcLoan>
{
    public int? Id { get; set; }
}
public class CreateUtcLoan : ICreateDb<UtcLoan>, IReturn<IdResponse>
{
    public string Name { get; set; } = "";
    [Input(Type = "datetime-local")]
    public DateTime LoanDate { get; set; }
    public DateTime? ReturnedDate { get; set; }
}
public class UpdateUtcLoan : IPatchDb<UtcLoan>, IReturn<IdResponse>
{
    public int Id { get; set; }
    public DateTime? LoanDate { get; set; }
    public DateTime? ReturnedDate { get; set; }
}

[NamedConnection("utcdates-reports")]
public class UtcReport
{
    [AutoIncrement]
    public int Id { get; set; }
    public DateTime RunAt { get; set; }
}
public class CreateUtcReport : ICreateDb<UtcReport>, IReturn<IdResponse>
{
    public DateTime RunAt { get; set; }
}

[NonParallelizable]
public class UtcDateTimesTests
{
    private const string BaseUrl = "http://localhost:20083";

    class AppHost(bool? utcDateTimes) : AppHostBase(nameof(UtcDateTimesTests), typeof(UtcDateTimesTests).Assembly)
    {
        public override void Configure() => SetConfig(new HostConfig { UtcDateTimes = utcDateTimes });
    }

    private string dbPath = "";
    private readonly HttpClient client = new() { BaseAddress = new Uri(BaseUrl) };

    [TearDown]
    public void TearDown()
    {
        AppHostBase.DisposeApp();
        OrmLiteConnectionFactory.NamedConnections.Remove("utcdates-reports");
        try { File.Delete(dbPath); } catch (IOException) { /* still in use */ }
    }

    [OneTimeTearDown]
    public void OneTimeTearDown() => client.Dispose();

    private async Task StartAsync(bool utc, string[] apis, bool? reportsUtc = null, bool? configured = null)
    {
        SqliteOrmLiteDialectProviderBase Dialect(bool useUtc)
        {
            var dialect = SqliteDialect.Create();
            dialect.UseUtc = useUtc;
            return dialect;
        }

        dbPath = Path.Combine(Path.GetTempPath(), $"utcdates-{Guid.NewGuid():N}.sqlite");
        var dbFactory = new OrmLiteConnectionFactory(dbPath, Dialect(utc));
        if (reportsUtc != null)
            dbFactory.RegisterConnection("utcdates-reports", "Data Source=/missing/reports.db;Mode=ReadOnly", Dialect(reportsUtc.Value));
        using (var db = dbFactory.OpenDbConnection())
            db.CreateTable<UtcLoan>();

        var root = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root, WebRootPath = root });
        // The AppHost scans the whole assembly, which has services with dependencies this host doesn't register
        builder.Host.UseDefaultServiceProvider(o => o.ValidateOnBuild = o.ValidateScopes = false);
        ServiceStackHost.InitOptions.ScriptContext.ScriptMethods.AddRange([new DbScriptsAsync(), new MyValidators()]);
        builder.Services.AddLogging(o => o.ClearProviders());
        builder.Services.AddSingleton<IDbConnectionFactory>(dbFactory);
        List<Type> Filter(List<Type> types) => types.Where(x => apis.Contains(x.Name)).ToList();
        builder.Services.AddPlugin(new AutoQueryFeature {
            FilterAutoQueryRequestTypes = Filter,
            FilterAutoCrudRequestTypes = Filter,
        });
        builder.Services.AddServiceStack(typeof(UtcDateTimesTests).Assembly);
        var app = builder.Build();
        app.UseServiceStack(new AppHost(configured), options => options.MapEndpoints());
        await app.StartAsync(BaseUrl);
    }

    static readonly string[] Loans = [nameof(QueryUtcLoans), nameof(CreateUtcLoan), nameof(UpdateUtcLoan)];

    private async Task<JsonElement> GetAsync(string path) =>
        JsonSerializer.Deserialize<JsonElement>(await client.GetStringAsync(path));

    private async Task<bool?> MetadataAsync() =>
        (await GetAsync("/metadata/app.json")).GetProperty("config").TryGetProperty("utcDateTimes", out var x) ? x.GetBoolean() : null;

    private async Task<bool?> SchemaAsync() =>
        (await GetAsync("/schema/CreateUtcLoan.json")).GetProperty("properties").GetProperty("ReturnedDate").TryGetProperty("ui", out var ui)
            && ui.TryGetProperty("utc", out var x) ? x.GetBoolean() : null;

    [TestCase(true, true)]
    [TestCase(false, null)]
    public async Task Tells_UIs_when_the_database_uses_UTC(bool utc, bool? expected)
    {
        await StartAsync(utc, Loans);
        Assert.That(await MetadataAsync(), Is.EqualTo(expected));
        Assert.That(await SchemaAsync(), Is.EqualTo(expected));
    }

    [TestCase(true, true, true)]
    [TestCase(true, false, null)]
    [TestCase(false, true, null)]
    public async Task All_databases_of_CRUD_APIs_need_to_use_UTC(bool utc, bool reportsUtc, bool? expected)
    {
        await StartAsync(utc, [..Loans, nameof(CreateUtcReport)], reportsUtc);
        Assert.That(await MetadataAsync(), Is.EqualTo(expected));
    }

    [Test]
    public async Task Connections_that_no_CRUD_API_uses_are_ignored()
    {
        await StartAsync(utc: true, Loans, reportsUtc: false);
        Assert.That(await MetadataAsync(), Is.True);
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task Apps_can_configure_it(bool utc, bool configured)
    {
        await StartAsync(utc, Loans, configured: configured);
        Assert.That(await MetadataAsync(), Is.EqualTo(configured));
        Assert.That(await SchemaAsync(), Is.EqualTo(configured ? true : null));
    }

    // What forms send, which needs to be the same time irrespective of the timezone of the server
    [Test]
    public async Task UTC_dates_sent_by_forms_are_returned_unchanged()
    {
        await StartAsync(utc: true, Loans);
        const string first = "2026-12-01T01:00:00.000Z", second = "2026-12-02T02:30:00.000Z";
        HttpContent[] contents = [
            new MultipartFormDataContent { { new StringContent("Form"), "name" }, { new StringContent(first), "loanDate" }, { new StringContent(first), "returnedDate" } },
            new StringContent($$"""{"Name":"Json","LoanDate":"{{first}}","ReturnedDate":"{{first}}"}""", Encoding.UTF8, "application/json"),
        ];
        foreach (var content in contents)
        {
            var response = await client.PostAsync("/api/CreateUtcLoan", content);
            var body = await response.Content.ReadAsStringAsync();
            Assert.That(response.IsSuccessStatusCode, body);
            var id = JsonSerializer.Deserialize<JsonElement>(body).GetProperty("id").GetString()!;
            await AssertDatesAsync(id, first, first);

            var patch = await client.PatchAsync("/api/UpdateUtcLoan",
                new MultipartFormDataContent { { new StringContent(id), "id" }, { new StringContent(second), "loanDate" } });
            Assert.That(patch.IsSuccessStatusCode, await patch.Content.ReadAsStringAsync());
            await AssertDatesAsync(id, second, first);
        }
    }

    private async Task AssertDatesAsync(string id, string loanDate, string returnedDate)
    {
        var row = (await GetAsync($"/api/QueryUtcLoans?Id={id}")).GetProperty("results")[0];
        foreach (var (name, expected) in new[] { ("loanDate", loanDate), ("returnedDate", returnedDate) })
        {
            var value = row.GetProperty(name).GetString()!;
            Assert.That(value, Does.EndWith("Z"));
            Assert.That(DateTimeOffset.Parse(value), Is.EqualTo(DateTimeOffset.Parse(expected)));
        }
    }
}
