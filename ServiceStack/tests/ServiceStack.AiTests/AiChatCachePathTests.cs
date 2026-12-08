#nullable enable
using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using ServiceStack.AI;

namespace ServiceStack.AiTests;

/// <summary>GHSA-m228-3j37-cgf5: /~cache/{tail} must not escape App_Data/chat/cache</summary>
public class AiChatCachePathTests
{
    string dir = null!;
    ChatAppData appData = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), $"ai-chat-cache-{Guid.NewGuid():N}", "chat");
        appData = new ChatAppData(dir);
    }

    [TearDown]
    public void TearDown()
    {
        var root = Path.GetDirectoryName(dir)!;
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [TestCase("ab/ab12cd.png")]
    [TestCase("ff/ff58a8c9562ca677fd126f5216d827e61167dbd44dc2dcdee10bc2bcc7285fb5.txt")]
    [TestCase("aa/document.md")]
    public void Resolves_cache_entries(string tail)
    {
        Assert.That(appData.TryGetCacheUrlPath(tail),
            Is.EqualTo(Path.Combine(appData.CacheDir, tail.Replace('/', Path.DirectorySeparatorChar))));
    }

    [TestCase("../user/victim/credentials/openai_subscription.json")]
    [TestCase("..%2fuser%2fvictim%2fprefs.json")]
    [TestCase("ab/../../user/victim/prefs.json")]
    [TestCase("ab/../../../chat-backup/x.txt")]
    [TestCase("ab\\..\\..\\user\\victim\\prefs.json")]
    [TestCase("pdf/victim/main.typ")]
    [TestCase("ab/.info.json")]
    [TestCase("ab/..")]
    [TestCase("/etc/passwd")]
    [TestCase("ab/sub/file.png")]
    [TestCase("")]
    [TestCase(null)]
    public void Rejects_traversal_and_non_cache_entries(string? tail)
    {
        Assert.That(appData.TryGetCacheUrlPath(tail), Is.Null);
    }

    [Test]
    public void GetCachePath_is_contained_to_cache_dir()
    {
        Assert.Throws<UnauthorizedAccessException>(() => appData.GetCachePath("../user/victim/prefs.json"));
        Assert.Throws<UnauthorizedAccessException>(() => appData.GetCachePath("../cache-other/x"));
        Assert.That(appData.GetCachePath(), Is.EqualTo(appData.CacheDir));
    }

    [Test]
    public void GetHomePath_rejects_sibling_dirs_sharing_its_prefix()
    {
        Assert.Throws<UnauthorizedAccessException>(() => appData.GetHomePath("../chat-backup/prefs.json"));
        Assert.Throws<UnauthorizedAccessException>(() => appData.GetHomePath("../../etc/passwd"));
        Assert.That(appData.GetHomePath("llms.json"), Is.EqualTo(Path.Combine(appData.BasePath, "llms.json")));
    }

    [TestCase("..")]
    [TestCase(".")]
    [TestCase("../user/victim")]
    [TestCase("a/b")]
    [TestCase("a\\b")]
    public void GetUserPath_rejects_names_that_are_not_a_single_segment(string user)
    {
        Assert.Throws<UnauthorizedAccessException>(() => appData.GetUserPath(user));
    }

    [Test]
    public void GetUserPath_resolves_valid_names()
    {
        Assert.That(appData.GetUserPath("alice@example.org"), Is.EqualTo(Path.Combine(appData.BasePath, "user", "alice@example.org")));
        Assert.That(appData.GetUserPath(null), Is.EqualTo(Path.Combine(appData.BasePath, "user", "default")));
    }

    [Test]
    public async Task Cache_route_does_not_serve_other_users_files()
    {
        using var host = new AiChatMigrationTestHost();
        typeof(ChatFeature).GetMethod("RegisterCoreRoutes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(host.Feature, null);

        var victimFile = Path.Combine(host.Feature.AppData.GetUserPath("victim"), "credentials", "secret.txt");
        host.Feature.AppData.WriteTextFile(victimFile, "victim-secret");
        var mirror = host.Feature.AppData.GetCachePath(Path.Combine("pdf", "victim"));
        host.Feature.AppData.WriteTextFile(Path.Combine(mirror, "main.typ"), "victim-template");

        // Kestrel decodes ..%2f into ../ before routing, so the handler sees the decoded tail
        foreach (var path in new[] {
            "/~cache/../user/victim/credentials/secret.txt",
            "/~cache/ab/../../user/victim/credentials/secret.txt",
            "/~cache/pdf/victim/main.typ",
        })
        {
            var result = await host.SendAsync("GET", path, "mallory") as ChatResult;
            Assert.That(result, Is.Not.Null, path);
            Assert.That(result!.Status, Is.EqualTo(403), path);
        }

        var own = host.Feature.SaveToCache("mallory-own"u8.ToArray(), "own.txt", "text/plain", "mallory");
        var ok = await host.SendAsync("GET", own.GetString("url")!, "mallory") as ChatFileResult;
        Assert.That(ok, Is.Not.Null);
        Assert.That(File.ReadAllText(ok!.FilePath), Is.EqualTo("mallory-own"));
    }
}
