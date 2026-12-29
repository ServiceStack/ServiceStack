#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
#if NET8_0_OR_GREATER
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
#endif

namespace ServiceStack;

/// <summary>
/// Implemented by plugins that check the App when it's run with --AppTasks=check, but not for each /_dev/status
/// request. Checks for both are added to ServiceStackHost.Checks.
/// </summary>
public interface IAppCheck
{
    /// <summary>
    /// The name of the check, which is the default Source of what it reports
    /// </summary>
    string CheckName { get; }

    /// <summary>
    /// Return what needs attention, if anything, without changing the App's files or databases
    /// </summary>
    IEnumerable<DevAttention> Check(AppCheckContext context);
}

public class AppCheckContext(ServiceStackHost appHost)
{
    public ServiceStackHost AppHost { get; } = appHost;

    /// <summary>
    /// The names of the checks that have completed
    /// </summary>
    public List<string> Checked { get; } = [];

    /// <summary>
    /// What needs attention from the checks that have run so far
    /// </summary>
    public List<DevAttention> Attention { get; } = [];

    internal bool IsSkipped { get; set; }

    /// <summary>
    /// Call when something couldn't be checked, so it isn't mistaken for having no problems
    /// </summary>
    public DevAttention NotChecked(string reason, string? hint = null)
    {
        IsSkipped = true;
        return new(DevAttention.Warning, null, "Not checked, " + reason) { Hint = hint };
    }

    /// <summary>
    /// Call when there's nothing to check, e.g. the App doesn't have a database
    /// </summary>
    public IEnumerable<DevAttention> NotApplicable()
    {
        IsSkipped = true;
        return [];
    }
}

/// <summary>
/// Something in the App a developer or AI Agent should look at
/// </summary>
public class DevAttention(string severity, string? source, string message)
{
    public const string Error = "error";
    public const string Warning = "warning";

    public string Severity { get; set; } = severity;
    /// <summary>
    /// What reported it, defaults to the name of the check
    /// </summary>
    public string? Source { get; set; } = source;
    public string Message { get; set; } = message;
    /// <summary>
    /// How to resolve it
    /// </summary>
    public string? Hint { get; set; }
    /// <summary>
    /// The file it's in, with its line number if known
    /// </summary>
    public string? At { get; set; }
    /// <summary>
    /// When it last happened, compare with when the App was last changed to see if it still happens
    /// </summary>
    public DateTime? LastSeen { get; set; }

    /// <summary>
    /// Where to find out more about it, e.g. the request that failed
    /// </summary>
    public string? Details { get; set; }

    internal DevAttention Clone() => (DevAttention)MemberwiseClone();
}

public class AppCheckResult
{
    /// <summary>
    /// Whether there are no errors, there may still be warnings
    /// </summary>
    public bool Ok { get; set; }
    /// <summary>
    /// The checks that were run, others aren't known to be OK
    /// </summary>
    public List<string> Checked { get; set; } = [];
    public List<DevAttention> Attention { get; set; } = [];
}

/// <summary>
/// Check the App for problems without starting its server:
/// <para>dotnet run --AppTasks=check</para>
/// <para>dotnet run --AppTasks=check:check.json (also writes the result to a file)</para>
/// Update the App's DTOs without starting its server:
/// <para>dotnet run --AppTasks=dtos</para>
/// </summary>
public static class AppCheck
{
    public const string TaskName = "check";
    public const string DtosTaskName = "dtos";

    /// <summary>
    /// Run all checks. When there are Startup Errors only those are reported, as other results can't be relied on.
    /// </summary>
    public static AppCheckResult Run(ServiceStackHost appHost)
    {
        var context = new AppCheckContext(appHost);
        // The same problem can fail many plugins, e.g. when the database isn't running
        context.Attention.AddRange(appHost.StartUpErrors.Map(ToAttention).GroupBy(x => x.Message).Select(x => x.First()));
        context.Checked.Add("startup");

        if (context.Attention.Count == 0)
        {
            foreach (var check in appHost.Checks.ToList())
            {
                RunCheck(context, check.Key, _ => check.Value());
            }
            if (AppTasks.Instance.Tasks.ContainsKey("migrate") && !appHost.Checks.ContainsKey("migrations"))
            {
                RunCheck(context, "migrations", ctx => [
                    ctx.NotChecked("as the App doesn't have the AdminDatabaseFeature plugin", "Register AdminDatabaseFeature")
                ]);
            }
            foreach (var check in appHost.Plugins.OfType<IAppCheck>().ToList())
            {
                RunCheck(context, check.CheckName, check.Check);
            }
        }

        return new AppCheckResult {
            Ok = context.Attention.All(x => x.Severity != DevAttention.Error),
            Checked = context.Checked,
            Attention = context.Attention
                .OrderBy(x => x.Severity == DevAttention.Error ? 0 : 1).ToList(), // stable, keeps the order of checks
        };
    }

    private static void RunCheck(AppCheckContext context, string name, Func<AppCheckContext, IEnumerable<DevAttention>> check)
    {
        context.IsSkipped = false;
        var attention = GetAttention(name, () => check(context));
        context.Attention.AddRange(attention);
        if (!context.IsSkipped)
            context.Checked.Add(name);
    }

    /// <summary>
    /// What the check reports, or its Exception if it fails
    /// </summary>
    internal static List<DevAttention> GetAttention(string name, Func<IEnumerable<DevAttention>> check)
    {
        try
        {
            var to = check().ToList();
            foreach (var item in to)
            {
                item.Source ??= name;
            }
            return to;
        }
        catch (Exception e)
        {
            return [new(DevAttention.Error, name, $"Check failed: {e.Message}")];
        }
    }

    internal static DevAttention ToAttention(ResponseStatus status) =>
        new(DevAttention.Error, "startup", $"{status.ErrorCode}: {status.Message}");

    /// <summary>
    /// The result as text, e.g. for the console
    /// </summary>
    public static string ToText(AppCheckResult result)
    {
        var errors = result.Attention.Count(x => x.Severity == DevAttention.Error);
        var warnings = result.Attention.Count - errors;
        var sb = new System.Text.StringBuilder();
        sb.Append($"check: {Plural(errors, "error")}, {Plural(warnings, "warning")} (checked {string.Join(", ", result.Checked)})\n");
        foreach (var item in result.Attention)
        {
            sb.Append($"\n{(item.Severity == DevAttention.Error ? "ERROR" : "WARN ")} {item.Source}: {item.Message}\n");
            if (item.At != null)
                sb.Append($"      At: {item.At}\n");
            if (item.Hint != null)
                sb.Append($"      {item.Hint}\n");
        }
        return sb.ToString();
    }

    private static string Plural(int count, string name) => $"{count} {name}{(count == 1 ? "" : "s")}";

#if NET8_0_OR_GREATER
    // Only registered when used, so it doesn't change what happens when an App has no AppTasks.
    // Apps can replace them by registering their own AppTask with the same name.
    internal static void RegisterTasks()
    {
        if (AppTasks.IsRunAsAppTask(TaskName))
            AppTasks.RegisterAfterInit(TaskName, RunCheckTask);
        if (AppTasks.IsRunAsAppTask(DtosTaskName))
            AppTasks.RegisterAfterInit(DtosTaskName, _ => RunDtosTask());
        if (AppTasks.IsRunAsAppTask(DevFeature.ApiTaskName)) // replaced by DevFeature when it's enabled
            AppTasks.RegisterAfterInit(DevFeature.ApiTaskName, _ => throw new InfoException(
                "It's only available in Development, with app.UseDevFeature() before UseServiceStack()"));
    }

    /// <summary>
    /// Only log warnings and errors when all the App is run for is one of these tasks, otherwise their result is hard
    /// to find in the logs from starting the App. Use e.g. --Logging:LogLevel:Default=Debug to see them.
    /// </summary>
    internal static void QuietLogs(IApplicationBuilder app)
    {
        if (app is WebApplication webApp && UseQuietLogs(Environment.GetCommandLineArgs()))
            ((IConfigurationBuilder)webApp.Configuration).AddInMemoryCollection(GetQuietLogLevels(webApp.Configuration)); // also reloads the log levels
    }

    public static bool UseQuietLogs(string[] args)
    {
        if (args.Any(x => x.TrimStart('-', '/').StartsWith("Logging:", StringComparison.OrdinalIgnoreCase)))
            return false;
        // Other tasks need their logs, e.g. the SQL that migrate runs
        var tasks = AppTasks.GetAppTaskCommands(args)?.Split(';').Select(x => x.LeftPart(':')).ToList();
        return tasks != null && (tasks.Contains(DevFeature.ApiTaskName) || tasks.All(x => x is TaskName or DtosTaskName));
    }

    public static Dictionary<string, string?> GetQuietLogLevels(IConfiguration configuration)
    {
        var levels = configuration.AsEnumerable()
            .Where(x => x.Value != null && x.Key.StartsWith("Logging:", StringComparison.OrdinalIgnoreCase)
                && x.Key.Contains("LogLevel:", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse<LogLevel>(x.Value, ignoreCase: true, out var level) && level < LogLevel.Warning)
            .ToDictionary(x => x.Key, string? (_) => nameof(LogLevel.Warning), StringComparer.OrdinalIgnoreCase);
        levels["Logging:LogLevel:Default"] = nameof(LogLevel.Warning);
        // Warns about not having a request, which these tasks don't
        levels["Logging:LogLevel:" + typeof(NetCore.NetCoreContainerAdapter).FullName] = nameof(LogLevel.Error);
        return levels;
    }

    private static void RunCheckTask(string[] args)
    {
        var path = args.Length > 0 && args[0].Length > 0 ? Path.GetFullPath(string.Join(",", args)) : null;
        if (path != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Delete(path); // don't leave the last result if this fails
        }

        var result = Run(HostContext.AssertAppHost());
        Console.WriteLine(ToText(result));

        if (path != null)
            File.WriteAllText(path, JsonSerializer.Serialize(result, DevFeature.JsonOptions));
        if (!result.Ok)
            throw new InfoException(Plural(result.Attention.Count(x => x.Severity == DevAttention.Error), "error") + " to resolve");
    }

    private static void RunDtosTask()
    {
        var result = HostContext.AssertPlugin<NativeTypesFeature>().GenerateDtos();
        foreach (var file in result.Updated)
            Console.WriteLine($"dtos: updated {file}");
        foreach (var file in result.OtherLocalUrls)
            Console.WriteLine($"dtos: skipped {file}, {result.Skipped[file]}");
        Console.WriteLine($"dtos: {result.Updated.Count} updated, {result.Unchanged.Count} unchanged");
        if (result.Errors.Count > 0)
            throw new InfoException(string.Join(", ", result.Errors.Select(x => $"{x.Key}: {x.Value}")));
        if (result.Updated.Count + result.Unchanged.Count == 0)
            throw new InfoException($"There are no DTOs of this App in {result.Directory}, set NativeTypesFeature.GenerateDtosOptions.Directory to where they are");
    }
#endif
}
