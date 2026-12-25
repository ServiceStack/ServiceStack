#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using ServiceStack.Logging;

namespace ServiceStack;

/// <summary>
/// Tasks to run once after the application has started. ServiceStack automatically runs
/// registered startup tasks in DebugMode.
/// </summary>
public class StartupTasks
{
    public static StartupTasks Instance { get; set; } = new();

    public ILog Log { get; set; } = new ConsoleLogger(typeof(StartupTasks));

    public Dictionary<string, Action> Tasks { get; } = new();

    private readonly Dictionary<string, Exception> errors = new();

    /// <summary>
    /// When all tasks last finished running, or null if they haven't
    /// </summary>
    public DateTime? CompletedAt { get; private set; }

    /// <summary>
    /// The tasks that failed the last time they were run
    /// </summary>
    public Dictionary<string, Exception> GetErrors()
    {
        lock (errors)
        {
            return new(errors);
        }
    }

    public static void Register(string taskName, Action startupTask)
    {
        if (string.IsNullOrWhiteSpace(taskName))
            throw new ArgumentNullException(nameof(taskName));
        if (startupTask == null)
            throw new ArgumentNullException(nameof(startupTask));

        var instance = Instance ??= new();
        lock (instance.Tasks)
        {
            instance.Tasks[taskName] = startupTask;
        }
    }

    public static void Run()
    {
        var instance = Instance;
        if (instance == null) return;

        KeyValuePair<string, Action>[] entries;
        lock (instance.Tasks)
        {
            entries = instance.Tasks.ToArray();
        }

        instance.CompletedAt = null;
        lock (instance.errors)
        {
            instance.errors.Clear();
        }

        var log = instance.Log ?? LogManager.GetLogger(typeof(StartupTasks));
        foreach (var entry in entries)
        {
            try
            {
                log.Info($"Running StartupTask '{entry.Key}'...");
                entry.Value();
            }
            catch (Exception e)
            {
                // Startup tasks are development conveniences and shouldn't prevent the host starting.
                log.Error($"StartupTask '{entry.Key}' failed", e);
                lock (instance.errors)
                {
                    instance.errors[entry.Key] = e;
                }
            }
        }
        instance.CompletedAt = DateTime.UtcNow;
    }
}
