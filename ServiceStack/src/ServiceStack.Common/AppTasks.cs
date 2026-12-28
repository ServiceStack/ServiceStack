#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ServiceStack.Logging;
using ServiceStack.Text;

namespace ServiceStack;

public interface IAppTask
{
    public string? Log { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedDate { get; set; }
    public Exception? Error { get; set; }
}

public class AppTaskResult
{
    public AppTaskResult(List<IAppTask> tasksRun)
    {
        TasksRun = tasksRun;
        TypesCompleted = tasksRun.Where(x => x.Error == null).Map(x => x.GetType());
    }

    public string GetLogs()
    {
        var sb = StringBuilderCache.Allocate();
        foreach (var instance in TasksRun)
        {
            var migrationType = instance.GetType();
            var descFmt = AppTasks.GetDescFmt(migrationType);
            sb.AppendLine($"# {migrationType.Name}{descFmt}");
            sb.AppendLine(instance.Log);
            sb.AppendLine();
        }
        return StringBuilderCache.ReturnAndFree(sb);
    }

    public Exception? Error { get; set; }
    public List<Type> TypesCompleted { get; }
    public List<IAppTask> TasksRun { get; }
    public bool Succeeded => Error == null && TasksRun.All(x => x.Error == null);
}

public class AppTasks
{
    public static AppTasks Instance { get; set; } = new();
    public ILog Log { get; set; } = new ConsoleLogger(typeof(AppTasks));
    public Dictionary<string, Action<string[]>> Tasks { get; } = new();

    /// <summary>
    /// Register Task to run in APP_TASKS=task1;task2
    /// </summary>
    public static void Register(string taskName, Action<string[]> appTask)
    {
        Instance.Tasks[taskName] = appTask;
        Instance.afterInitTasks.Remove(taskName);
    }

    private readonly HashSet<string> afterInitTasks = [];
    private int nextTask; // tasks before this have already run

    /// <summary>
    /// Register a Task that needs an initialized AppHost, e.g. its plugins and APIs. It runs at the end of
    /// UseServiceStack(), before the server and its hosted services start, irrespective of when AppTasks.Run() is called.
    /// </summary>
    public static void RegisterAfterInit(string taskName, Action<string[]> appTask)
    {
        Instance.Tasks[taskName] = appTask;
        Instance.afterInitTasks.Add(taskName);
    }

    public static string? GetAppTaskCommands() => GetAppTaskCommands(Environment.GetCommandLineArgs());

    public static string? GetAppTaskCommands(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.IndexOf('=') == -1)
                continue;
            var key = arg.LeftPart('=').TrimPrefixes("/", "--");
            if (key == nameof(AppTasks))
                return arg.RightPart('=');
        }
        return null;
    }

    public static bool IsRunAsAppTask() => GetAppTaskCommands() != null;

    /// <summary>
    /// Whether the App is being run with this AppTask
    /// </summary>
    public static bool IsRunAsAppTask(string taskName) =>
        GetAppTaskCommands()?.Split(';').Any(x => x.LeftPart(':') == taskName) == true;

    public static int? RanAsTask() => RanAsTask(Environment.GetCommandLineArgs());

    /// <summary>
    /// Run the AppTasks in the command-line args. Returns null if there are none, 0 if they all succeeded or the
    /// 1-based index of the first AppTask that failed or is not registered.
    /// </summary>
    public static int? RanAsTask(string[] commandLineArgs) => RanAsTask(commandLineArgs, afterInit:true);

    /// <summary>
    /// When not afterInit, it stops before the first AppTask that needs an initialized AppHost and returns null so the
    /// App continues to start. The remaining AppTasks run when it's next called with afterInit.
    /// </summary>
    public static int? RanAsTask(string[] commandLineArgs, bool afterInit)
    {
        var appTasksStr = GetAppTaskCommands(commandLineArgs);
        if (appTasksStr != null)
        {
            var tasks = Instance.Tasks;
            if (tasks.Count > 0)
            {
                var appTasks = appTasksStr.Split(';');
                for (var i = Instance.nextTask; i < appTasks.Length; i++)
                {
                    var appTaskWithArgs = appTasks[i];
                    var appTask = appTaskWithArgs.LeftPart(':');
                    var args = appTaskWithArgs.IndexOf(':') >= 0
                        ? appTaskWithArgs.RightPart(':').Split(',')
                        : [];
                    
                    if (!tasks.TryGetValue(appTask, out var taskFn))
                    {
                        Instance.Log.Error($"Unknown AppTask '{appTask}' was not registered with this App, registered tasks: {string.Join(", ", tasks.Keys)}");
                        return i + 1; // an unknown AppTask is a failure, so typos don't exit with success
                    }

                    if (!afterInit && Instance.afterInitTasks.Contains(appTask))
                    {
                        Instance.nextTask = i;
                        return null;
                    }

                    try
                    {
                        Instance.Log.Info($"Running AppTask '{appTask}'...");
                        taskFn(args);
                    }
                    catch (InfoException e) // expected failures, where a StackTrace doesn't help
                    {
                        Instance.Log.Error($"Failed to run AppTask '{appTask}': {e.Message}");
                        return i + 1;
                    }
                    catch (Exception e)
                    {
                        Instance.Log.Error($"Failed to run AppTask '{appTask}'", e);
                        return i + 1; // return 1-based index of AppTask that failed
                    }
                }
            }
            else
            {
                Instance.Log.Info("No AppTasks to run, exiting...");
            }
            return 0;
        }
        return null;
    }

    public static void Run(Action? onExit=null) => Run(onExit, afterInit:false);

    /// <summary>
    /// Run the remaining AppTasks when any of them need an initialized AppHost, otherwise when they run is unchanged
    /// </summary>
    public static void RunAfterInit(Action? onExit=null)
    {
        var tasks = GetAppTaskCommands()?.Split(';').Skip(Instance.nextTask);
        if (tasks?.Any(x => Instance.afterInitTasks.Contains(x.LeftPart(':'))) == true)
            Run(onExit, afterInit:true);
    }

    private static void Run(Action? onExit, bool afterInit)
    {
        var exitCode = RanAsTask(Environment.GetCommandLineArgs(), afterInit);
        if (exitCode != null)
        {
            onExit?.Invoke();
            Environment.Exit(exitCode.Value);
            // Trying to Stop Application before app.Run() throws Unhandled exception. System.OperationCanceledException
            // var appLifetime = ApplicationServices.Resolve<IHostApplicationLifetime>();
            // Environment.ExitCode = exitCode;
            // appLifetime.StopApplication();
        }
    }

    public static string GetDescFmt(Type nextRun)
    {
        var desc = GetDesc(nextRun);
        return desc != null ? " '" + desc + "'" : "";
    }

    public static string? GetDesc(Type nextRun)
    {
        var desc = nextRun.GetDescription() ?? nextRun.FirstAttribute<NotesAttribute>()?.Notes;
        return desc;
    }
    
}