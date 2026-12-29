#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NUnit.Framework;
using ServiceStack.Data;
using ServiceStack.OrmLite;

namespace ServiceStack.Extensions.Tests;

/// <summary>
/// --AppTasks=check, which runs without starting the server
/// </summary>
[NonParallelizable]
public class AppCheckTests
{
    private const string LocalUrl = "http://localhost:20063";
    private string dir = null!;
    private string DtosPath => Path.Combine(dir, "client", "dtos.ts");
    private OrmLiteConnectionFactory dbFactory = null!;

    class AppHost() : AppHostBase(nameof(AppCheckTests), typeof(AppCheckTests).Assembly);

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "appcheck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "client"));
        dbFactory = new OrmLiteConnectionFactory(Path.Combine(dir, "app.db"), SqliteDialect.Provider);
    }

    [TearDown]
    public void TearDown()
    {
        AppHostBase.DisposeApp();
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { /* still in use */ }
    }

    private ServiceStackHost Init(bool useDb = true, bool migrated = true)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = dir });
        builder.Host.UseDefaultServiceProvider(o => {
            o.ValidateOnBuild = false;
            o.ValidateScopes = false;
        });
        builder.Configuration["urls"] = LocalUrl;
        builder.Services.AddLogging(o => o.ClearProviders());
        if (useDb)
        {
            builder.Services.AddSingleton<IDbConnectionFactory>(dbFactory);
            builder.Services.AddPlugin(new AdminDatabaseFeature {
                // The assembly has the models of other fixtures
                ModelTypesFilter = type => type.Name is nameof(SchemaDiffProduct) or nameof(SchemaDiffCategory),
            });
        }
        builder.Services.AddServiceStack(typeof(AppCheckTests).Assembly);
        var appHost = new AppHost();
        builder.Build().UseServiceStack(appHost);
        appHost.GetPlugin<NativeTypesFeature>().GenerateDtosOptions.Directory = "client"; // relative to content root
        if (migrated)
            appHost.Checks["migrations"] = () => [];
        return appHost;
    }

    private void CreateTables<TProduct>()
    {
        using var db = dbFactory.OpenDbConnection();
        db.DropAndCreateTable<TProduct>();
        db.DropAndCreateTable<SchemaDiffCategory>();
    }

    private void WriteDtos(string baseUrl = LocalUrl)
    {
        File.WriteAllText(DtosPath, $"/* Options:\nDate: 2000-01-01 00:00:00\nVersion: 1.0\nBaseUrl: {baseUrl}\n\nIncludeTypes: SchemaDiffCategory\n*/\n\nstale\n");
    }

    private static string[] Of(AppCheckResult result, string source, string? severity = null) => result.Attention
        .Where(x => x.Source == source && (severity == null || x.Severity == severity)).Select(x => x.Message).ToArray();

    [Test]
    public void Reports_nothing_when_there_are_no_problems()
    {
        CreateTables<SchemaDiffProduct>();
        WriteDtos();
        var appHost = Init();
        var generated = appHost.GetPlugin<NativeTypesFeature>().GenerateDtos();
        Assert.That(generated.Updated, Has.Count.EqualTo(1));
        // Upgrading ServiceStack or checking out files with other line endings doesn't make DTOs out of date
        File.WriteAllText(DtosPath, File.ReadAllText(DtosPath).Replace("\nVersion: ", "\nVersion: 1").Replace("\n", "\r\n"));

        var result = AppCheck.Run(appHost);
        Assert.That(result.Attention.Select(x => x.Message), Is.Empty);
        Assert.That(result.Ok);
        Assert.That(result.Checked, Is.EquivalentTo(new[] { "startup", "migrations", "schema", "dtos" }));
        Assert.That(AppCheck.ToText(result), Does.StartWith("check: 0 errors, 0 warnings (checked "));
    }

    [Test]
    public void Missing_columns_are_errors_and_other_differences_are_warnings()
    {
        CreateTables<SchemaDiffProductV1>();
        var result = AppCheck.Run(Init());

        Assert.That(result.Ok, Is.False);
        Assert.That(Of(result, "schema", DevAttention.Error).Single(), Does.Contain("SchemaDiffProduct.Stock isn't in the database"));
        var warnings = Of(result, "schema", DevAttention.Warning);
        Assert.That(warnings.Any(x => x.Contains("SchemaDiffProduct.Sku")));
        Assert.That(warnings.Any(x => x.Contains("SchemaDiffProduct.Barcode")));
        Assert.That(warnings.Any(x => x.Contains("created again")), Is.False, "how changes are made isn't a problem");
        Assert.That(result.Attention[0].Severity, Is.EqualTo(DevAttention.Error), "errors are first");
        Assert.That(result.Attention[0].Hint, Does.Contain("migrate.new"));
    }

    [Test]
    public void Missing_tables_are_errors()
    {
        var result = AppCheck.Run(Init());
        Assert.That(Of(result, "schema", DevAttention.Error), Has.Length.EqualTo(2));
    }

    [Test]
    public void Reports_migrations_to_run_instead_of_the_schema_without_running_them()
    {
        var result = AppCheck.Run(Init(migrated: false));

        Assert.That(result.Ok, Is.False);
        Assert.That(Of(result, "migrations", DevAttention.Error), Does.Contain("Migration1001 has not been run"));
        Assert.That(Of(result, "schema", DevAttention.Warning).Single(), Does.StartWith("Not checked"));
        Assert.That(result.Checked, Does.Contain("migrations").And.Not.Contain("schema"));
        using var db = dbFactory.OpenDbConnection();
        Assert.That(db.GetTableNames(), Is.Empty, "should not change the database");
    }

    [Test]
    public void Out_of_date_DTOs_are_a_warning_and_not_changed()
    {
        WriteDtos();
        var before = File.ReadAllText(DtosPath);
        var result = AppCheck.Run(Init(useDb: false));

        Assert.That(result.Ok);
        Assert.That(Of(result, "dtos", DevAttention.Warning).Single(), Does.Contain("dtos.ts is out of date"));
        Assert.That(File.ReadAllText(DtosPath), Is.EqualTo(before));
        Assert.That(result.Checked, Does.Contain("dtos").And.Not.Contain("schema"));
    }

    [TestCase("http://localhost:20064", 1)]    // could be this App with other settings
    [TestCase("https://example.org", 0)]       // the DTOs of another App
    public void Reports_DTOs_that_could_be_this_App_but_were_not_checked(string baseUrl, int warnings)
    {
        WriteDtos(baseUrl);
        var result = AppCheck.Run(Init(useDb: false));
        Assert.That(Of(result, "dtos", DevAttention.Warning), Has.Length.EqualTo(warnings));
    }

    [Test]
    public void Only_reports_startup_errors_when_there_are_any()
    {
        WriteDtos();
        var appHost = Init();
        appHost.StartUpErrors.Add(new ResponseStatus("Exception", "broken plugin"));
        appHost.StartUpErrors.Add(new ResponseStatus("Exception", "broken plugin")); // only reported once
        var result = AppCheck.Run(appHost);

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Attention.Single().Message, Is.EqualTo("Exception: broken plugin"));
        Assert.That(result.Checked, Is.EqualTo(new[] { "startup" }));
    }

    [Test]
    public void Runs_the_checks_of_the_App_and_continues_after_one_fails()
    {
        var appHost = Init(useDb: false);
        appHost.Checks["broken"] = () => throw new Exception("no connection");
        appHost.Checks["custom"] = () => [new DevAttention(DevAttention.Warning, null, "look at this") { Hint = "do that" }];
        var result = AppCheck.Run(appHost);

        Assert.That(Of(result, "broken", DevAttention.Error).Single(), Is.EqualTo("Check failed: no connection"));
        Assert.That(Of(result, "custom", DevAttention.Warning).Single(), Is.EqualTo("look at this"));
        Assert.That(AppCheck.ToText(result), Does.Contain("WARN  custom: look at this\n      do that\n"));
    }
}

/// <summary>
/// Tasks that print a result don't log how the App started
/// </summary>
public class AppCheckQuietLogsTests
{
    [TestCase("--AppTasks=check", true)]
    [TestCase("--AppTasks=check:check.json", true)]
    [TestCase("--AppTasks=dtos;check", true)]
    [TestCase("--AppTasks=api:Hello?Name=a", true)]
    [TestCase("--AppTasks=migrate", false)]
    [TestCase("--AppTasks=migrate;check", false)]
    [TestCase("--urls=http://localhost:5000", false)]
    public void Only_quiets_logs_of_tasks_that_print_a_result(string arg, bool expected)
    {
        Assert.That(AppCheck.UseQuietLogs([arg]), Is.EqualTo(expected));
        Assert.That(AppCheck.UseQuietLogs([arg, "--Logging:LogLevel:Default=Debug"]), Is.False);
    }

    [Test]
    public void Quiet_logs_only_raises_levels_below_Warning()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["Logging:LogLevel:Default"] = "Debug",
            ["Logging:LogLevel:MyApp"] = "Information",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Error",
            ["Logging:Console:LogLevel:Default"] = "Trace",
        }).Build();

        var levels = AppCheck.GetQuietLogLevels(config);

        Assert.That(levels["Logging:LogLevel:Default"], Is.EqualTo("Warning"));
        Assert.That(levels["Logging:LogLevel:MyApp"], Is.EqualTo("Warning"));
        Assert.That(levels["Logging:Console:LogLevel:Default"], Is.EqualTo("Warning"));
        Assert.That(levels.ContainsKey("Logging:LogLevel:Microsoft.AspNetCore"), Is.False);
    }
}
