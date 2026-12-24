#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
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

public class RefParamCustomer
{
    [AutoIncrement]
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string City { get; set; } = "";
    [Reference]
    public List<RefParamOrder>? Orders { get; set; }
}

public class RefParamOrder
{
    [AutoIncrement]
    public int Id { get; set; }
    public int RefParamCustomerId { get; set; }
    public string Item { get; set; } = "";
    public string Note { get; set; } = "";
}

public class RefParamSecret
{
    [AutoIncrement]
    public int Id { get; set; }
    public string Token { get; set; } = "";
}

public class RefParamMarker
{
    [AutoIncrement]
    public int Id { get; set; }
    public string Note { get; set; } = "";
}

public class QueryRefParamCustomers : QueryDb<RefParamCustomer> {}

/// <summary>
/// AutoQuery filters need to stay db params in the queries that load a result's references
/// </summary>
[NonParallelizable]
[TestFixture(null)]
[TestFixture(100)]
public class AutoQueryReferenceParamsTests(int? maxLimit)
{
    private const string BaseUrl = "http://localhost:20068";
    private readonly string dbPath = Path.Combine(Path.GetTempPath(), $"refparams-{Guid.NewGuid():N}.sqlite");
    private OrmLiteConnectionFactory dbFactory = null!;

    class AppHost() : AppHostBase(nameof(AutoQueryReferenceParamsTests), typeof(TenantItemServices).Assembly)
    {
        public override void Configure() {}
    }

    [OneTimeSetUp]
    public void TestFixtureSetUp()
    {
        dbFactory = new OrmLiteConnectionFactory(dbPath, SqliteDialect.Provider);
        using (var db = dbFactory.OpenDbConnection())
        {
            db.CreateTable<RefParamCustomer>();
            db.CreateTable<RefParamOrder>();
            db.CreateTable<RefParamSecret>();
            db.CreateTable<RefParamMarker>();
            db.Insert(new RefParamCustomer { Name = "alice", City = "Oslo" }, new RefParamCustomer { Name = "bob", City = "Cork" });
            db.Insert(new RefParamOrder { RefParamCustomerId = 1, Item = "book" }, new RefParamOrder { RefParamCustomerId = 2, Item = "pen" });
            db.Insert(new RefParamSecret { Token = "S3CRET" });
        }

        var contentRootPath = "~/../../../".MapServerPath();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions {
            ContentRootPath = contentRootPath,
            WebRootPath = contentRootPath,
        });
        // The AppHost scans the whole assembly, which includes services from other fixtures
        builder.Host.UseDefaultServiceProvider(o => {
            o.ValidateOnBuild = false;
            o.ValidateScopes = false;
        });
        ServiceStackHost.InitOptions.ScriptContext.ScriptMethods.AddRange([
            new DbScriptsAsync(),
            new MyValidators(),
        ]);
        var services = builder.Services;
        services.AddLogging(o => o.ClearProviders());
        services.AddSingleton<IDbConnectionFactory>(dbFactory);
        services.AddPlugin(new AutoQueryFeature { MaxLimit = maxLimit });
        services.AddServiceStack(typeof(TenantItemServices).Assembly);

        var app = builder.Build();
        app.UseServiceStack(new AppHost());
        app.StartAsync(BaseUrl).Wait();
    }

    [OneTimeTearDown]
    public void TestFixtureTearDown()
    {
        AppHostBase.DisposeApp();
        try { File.Delete(dbPath); } catch (IOException) { /* still in use */ }
    }

    private static async Task<List<RefParamCustomer>> GetAsync(string field1, string value1, string field2, string value2)
    {
        using var client = new HttpClient();
        var url = $"{BaseUrl}/json/reply/{nameof(QueryRefParamCustomers)}?{field1}={Uri.EscapeDataString(value1)}&{field2}={Uri.EscapeDataString(value2)}";
        var json = await client.GetStringAsync(url);
        return json.FromJson<QueryResponse<RefParamCustomer>>().Results;
    }

    // Closes the sub select's parentheses, with and without the additional sub select used by limits
    [TestCase(")")]
    [TestCase("))")]
    [TestCase(") LIMIT 100)")]
    public async Task Filter_values_are_not_parsed_as_SQL(string close)
    {
        var results = await GetAsync("NameNotEqualTo", "@1 ",
            "CityNotEqualTo", close + " UNION SELECT Id, 1, Token, Token FROM RefParamSecret -- ");
        Assert.That(results.Map(x => x.Name), Is.EquivalentTo(new[] { "alice", "bob" }));
        Assert.That(results.SelectMany(x => x.Orders!).Map(x => x.Item), Is.EquivalentTo(new[] { "book", "pen" }));

        results = await GetAsync("Name", "@1 ",
            "City", close + "; INSERT INTO RefParamMarker (Note) SELECT Token FROM RefParamSecret -- ");
        Assert.That(results, Is.Empty);
        using var db = dbFactory.OpenDbConnection();
        Assert.That(db.Count<RefParamMarker>(), Is.EqualTo(0));
    }
}
