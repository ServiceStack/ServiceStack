using System;
using NUnit.Framework;

namespace ServiceStack.Common.Tests;

[TestFixture]
public class AppTaskTests
{
    [Test]
    public void Does_ignore_non_AppTask_commands()
    {
        Assert.That(AppTasks.GetAppTaskCommands(new[] { "--configDir=/firstConfigDir", "--configDir=/secondConfigDir" }), Is.Null);
        Assert.That(AppTasks.GetAppTaskCommands(new[] { "-v", "/vol1:/vol1", "-v", "/vol2:/vol2" }), Is.Null);
    }

    [Test]
    public void Does_parse_AppTask_commands()
    {
        Assert.That(AppTasks.GetAppTaskCommands(new[] { "app.dll", "--AppTasks=task1:arg1,arg2;task2:arg1,arg2" }), 
            Is.EqualTo("task1:arg1,arg2;task2:arg1,arg2"));
        Assert.That(AppTasks.GetAppTaskCommands(new[] { "run", "--AppTasks=migrate" }), 
            Is.EqualTo("migrate"));
        Assert.That(AppTasks.GetAppTaskCommands(new[] { "run", "--AppTasks=migrate.revert:last" }), 
            Is.EqualTo("migrate.revert:last"));
    }

    [Test]
    public void Does_run_all_StartupTasks_and_continue_after_errors()
    {
        var hold = StartupTasks.Instance;
        try
        {
            StartupTasks.Instance = new StartupTasks();
            var completed = false;

            StartupTasks.Register("fails", () => throw new Exception("failed"));
            StartupTasks.Register("completes", () => completed = true);

            StartupTasks.Run();

            Assert.That(completed, Is.True);
        }
        finally
        {
            StartupTasks.Instance = hold;
        }
    }

    [TestCase("ok1;ok2", 0, "ok1,ok2")]
    [TestCase("ok1;unknown;ok2", 2, "ok1")]
    [TestCase("unknown", 1, "")]
    [TestCase("ok1;fails;ok2", 2, "ok1")]
    public void RanAsTask_returns_index_of_failed_or_unknown_task(string appTasks, int exitCode, string expectedRan)
    {
        var hold = AppTasks.Instance;
        try
        {
            AppTasks.Instance = new AppTasks();
            var ran = new System.Collections.Generic.List<string>();
            AppTasks.Register("ok1", _ => ran.Add("ok1"));
            AppTasks.Register("ok2", _ => ran.Add("ok2"));
            AppTasks.Register("fails", _ => throw new Exception("failed"));

            Assert.That(AppTasks.RanAsTask(["app.dll", "--AppTasks=" + appTasks]), Is.EqualTo(exitCode));
            Assert.That(string.Join(",", ran), Is.EqualTo(expectedRan));
        }
        finally
        {
            AppTasks.Instance = hold;
        }
    }

    // ran before the AppHost is initialized | ran after it's initialized
    [TestCase("early1;early2", 0, "early1,early2", null, "")]
    [TestCase("after", null, "", 0, "after")]
    [TestCase("early1;after", null, "early1", 0, "after")]
    [TestCase("after;early1", null, "", 0, "after,early1")]
    [TestCase("early1;after;early2", null, "early1", 0, "after,early2")]
    [TestCase("unknown;after", 1, "", null, "")]
    [TestCase("fails;after", 1, "", null, "")]
    [TestCase("early1;after;fails", null, "early1", 3, "after")]
    [TestCase("early1;after;unknown", null, "early1", 3, "after")]
    public void Tasks_registered_with_RegisterAfterInit_wait_for_an_initialized_AppHost(
        string appTasks, int? earlyExitCode, string ranEarly, int? afterExitCode, string ranAfter)
    {
        var hold = AppTasks.Instance;
        try
        {
            AppTasks.Instance = new AppTasks();
            var ran = new System.Collections.Generic.List<string>();
            AppTasks.Register("early1", _ => ran.Add("early1"));
            AppTasks.Register("early2", _ => ran.Add("early2"));
            AppTasks.Register("fails", _ => throw new Exception("failed"));
            AppTasks.RegisterAfterInit("after", _ => ran.Add("after"));
            string[] args = ["app.dll", "--AppTasks=" + appTasks];

            Assert.That(AppTasks.RanAsTask(args, afterInit:false), Is.EqualTo(earlyExitCode));
            Assert.That(string.Join(",", ran), Is.EqualTo(ranEarly));
            if (earlyExitCode != null)
                return; // the App exits

            ran.Clear();
            Assert.That(AppTasks.RanAsTask(args, afterInit:true), Is.EqualTo(afterExitCode));
            Assert.That(string.Join(",", ran), Is.EqualTo(ranAfter));
        }
        finally
        {
            AppTasks.Instance = hold;
        }
    }

    [Test]
    public void RanAsTask_returns_null_without_AppTasks() =>
        Assert.That(AppTasks.RanAsTask(["app.dll"]), Is.Null);
}
