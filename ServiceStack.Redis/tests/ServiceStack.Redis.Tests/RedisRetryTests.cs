using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace ServiceStack.Redis.Tests;

/// <summary>
/// A retried command must only be sent once on the new connection, otherwise its extra reply is returned to the
/// next command. Uses an in-process server so it doesn't need redis-server.
/// </summary>
[TestFixture, NonParallelizable]
public class RedisRetryTests
{
    int previousVersion;
    int? previousAssumption;
    [SetUp] public void Before()
    {
        previousVersion = RedisNativeClient.ServerVersionNumber;
        previousAssumption = RedisConfig.AssumeServerVersion;
        RedisConfig.AssumeServerVersion = 7000;
    }
    [TearDown] public void After()
    {
        RedisNativeClient.ServerVersionNumber = previousVersion;
        RedisConfig.AssumeServerVersion = previousAssumption;
    }

    static string Reply(string[] args) => args[0] switch
    {
        "GET" => $"${args[1].Length}\r\n{args[1]}\r\n",
        "INCR" => ":1\r\n",
        "PING" => "+PONG\r\n",
        "ROLE" => "*3\r\n$6\r\nmaster\r\n:0\r\n*0\r\n",
        _ => "+OK\r\n",
    };

    static RedisAsyncConnectionTests.Server CreateServer() => new((_, args) => Task.FromResult(Reply(args)));

    static int Count(RedisAsyncConnectionTests.Server server, string cmd, string key)
    {
        lock (server.Commands) return server.Commands.Count(x => x[0] == cmd && x[1] == key);
    }

    static RedisClient CreateClient(RedisAsyncConnectionTests.Server server, bool useFilter)
    {
        var redis = new RedisClient(new RedisEndpoint("127.0.0.1", server.Port) { RetryTimeout = 5000, ReceiveTimeout = 2000 });
        if (useFilter)
            redis.ConnectionFilter = client => client.Ping();
        return redis;
    }

    // Fail the next flushes, after the command was written to the send buffer
    static void FailNextFlush(RedisClient redis, params Exception[] errors)
    {
        var i = 0;
        redis.OnBeforeFlush = () =>
        {
            if (i < errors.Length) throw errors[i++];
        };
    }

    [TestCase(false)][TestCase(true)]
    public async Task Retry_after_socket_error_sends_command_once(bool useFilter)
    {
        await using var server = CreateServer();
        using var redis = CreateClient(server, useFilter);
        redis.Ping();
        FailNextFlush(redis, new SocketException((int)SocketError.ConnectionReset));

        Assert.That(redis.GetValue("a"), Is.EqualTo("a"));
        Assert.That(redis.GetValue("b"), Is.EqualTo("b"));
        Assert.That(redis.GetValue("c"), Is.EqualTo("c"));
        Assert.That(Count(server, "GET", "a"), Is.EqualTo(1));
    }

    [TestCase(false)][TestCase(true)]
    public async Task Async_retry_after_socket_error_sends_command_once(bool useFilter)
    {
        await using var server = CreateServer();
        await using var redis = CreateClient(server, useFilter);
        IRedisClientAsync client = redis;
        await client.PingAsync();
        FailNextFlush(redis, new SocketException((int)SocketError.ConnectionReset));

        Assert.That(await client.GetValueAsync("a"), Is.EqualTo("a"));
        Assert.That(await client.GetValueAsync("b"), Is.EqualTo("b"));
        Assert.That(await client.GetValueAsync("c"), Is.EqualTo("c"));
        Assert.That(Count(server, "GET", "a"), Is.EqualTo(1));
    }

    [TestCase(false)][TestCase(true)]
    public async Task Retry_after_connection_closed_sends_command_once(bool useFilter)
    {
        // The 1st INCR is received but its connection is closed without a reply
        var closed = 0;
        await using var server = new RedisAsyncConnectionTests.Server((_, args) => Task.FromResult(
            args[0] == "INCR" && Interlocked.Exchange(ref closed, 1) == 0 ? null : Reply(args)));
        using var redis = CreateClient(server, useFilter);

        Assert.That(redis.IncrementValue("a"), Is.EqualTo(1));
        Assert.That(redis.GetValue("b"), Is.EqualTo("b"));
        Assert.That(redis.GetValue("c"), Is.EqualTo("c"));
        Assert.That(Count(server, "INCR", "a"), Is.EqualTo(2), "Once on each connection");
    }

    [Test]
    public async Task Async_non_socket_error_when_retrying_closes_connection()
    {
        await using var server = CreateServer();
        await using var redis = CreateClient(server, useFilter: false);
        IRedisClientAsync client = redis;
        await client.PingAsync();
        FailNextFlush(redis, new SocketException((int)SocketError.ConnectionReset), new IOException("TLS error"));

        try { await client.GetValueAsync("a"); Assert.Fail("Expected error"); }
        catch (RedisException) { }
        Assert.That(redis.HasConnected, Is.False);
        Assert.That(await client.GetValueAsync("b"), Is.EqualTo("b"));
    }

    [Test]
    public async Task Pooled_client_does_not_return_reply_of_previous_users_retried_command()
    {
        // The 1st GET times out. Any duplicate GET is answered late, after the client was returned to the pool
        var gets = 0;
        await using var server = new RedisAsyncConnectionTests.Server(async (_, args) =>
        {
            if (args[0] == "GET" && args[1] == "a")
            {
                var i = Interlocked.Increment(ref gets);
                if (i == 1) { await Task.Delay(1000); return null; }
                if (i > 2) await Task.Delay(300);
            }
            return Reply(args);
        });
        using var manager = new RedisManagerPool($"127.0.0.1:{server.Port}?ReceiveTimeout=500", new RedisPoolConfig { MaxPoolSize = 1 });

        foreach (var key in new[] { "a", "b", "c" })
        {
            using var redis = manager.GetClient();
            Assert.That(redis.GetValue(key), Is.EqualTo(key));
        }
        Assert.That(Count(server, "GET", "a"), Is.EqualTo(2), "Once on each connection");
    }
}
